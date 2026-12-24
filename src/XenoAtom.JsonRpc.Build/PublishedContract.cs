// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace XenoAtom.JsonRpc.Build;

/// <summary>
/// An error in a published contract or schema.
/// </summary>
internal sealed class ContractError(string code, string message, int line)
{
    /// <summary>A change that breaks somebody, or a contract or a schema that is gone.</summary>
    public const string Breaking = "JRPC101";

    /// <summary>A change that breaks nobody, but is not published.</summary>
    public const string NotPublished = "JRPC102";

    /// <summary>A file that is something else than its name says.</summary>
    public const string Unreadable = "JRPC103";

    public string Code { get; } = code;

    public string Message { get; } = message;

    /// <summary>The line in the published file, from 1 on.</summary>
    public int Line { get; } = line;
}

/// <summary>
/// Checks the current description of a contract against the published one, which the project has committed.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><description><c>JRPC101</c>: a change that breaks programs. One error for each change. Also when the project has no such contract any more, see <see cref="CheckRemoved"/>.</description></item>
/// <item><description>
/// <c>JRPC102</c>: only other changes, but the minor version is not higher. One error for all changes, because one number solves them. Also when the minor version went down,
/// even without a change: a version that was published once is never another one.
/// </description></item>
/// <item><description><c>JRPC103</c>: the published file is not the description of this contract.</description></item>
/// </list>
/// A minor version that is higher without a change is allowed, because a method can do more with the same parameters. Several changes until the next publication need only one new minor version.
/// </remarks>
internal static class PublishedContract
{
    /// <summary>
    /// Finds the errors.
    /// </summary>
    /// <param name="published">The text of the published file.</param>
    /// <param name="current">The current description.</param>
    public static List<ContractError> Check(string published, string current)
    {
        using var newDocument = JsonDocument.Parse(current);
        var (name, major, minor) = GetVersion(newDocument.RootElement);
        JsonDocument? oldDocument = null;
        try
        {
            oldDocument = JsonDocument.Parse(published);
            var (oldName, oldMajor, oldMinor) = GetVersion(oldDocument.RootElement);
            if (oldName != name || oldMajor != major) return [new ContractError(ContractError.Unreadable, $"This file describes '{oldName}' {oldMajor}.{oldMinor}, but its name is that of '{name}' {major}.{minor}.", 1)];
            return Check(published, name, major, minor, oldMinor, ContractComparer.Compare(oldDocument.RootElement, newDocument.RootElement));
        }
        catch (Exception exception) when (IsUnreadable(exception))
        {
            return [CreateUnreadableError($"a description of '{name}'", exception)];
        }
        finally
        {
            oldDocument?.Dispose();
        }
    }

    /// <summary>
    /// Finds the error of a published file that belongs to no contract of the project: the contract was removed, or it has another name now.
    /// </summary>
    /// <param name="fileName">The name of the file.</param>
    /// <param name="published">Its text.</param>
    /// <returns>The error, or null when this library has not written the file: another description or a damaged one, of which nobody knows what it was.</returns>
    public static ContractError? CheckRemoved(string fileName, string published)
    {
        try
        {
            using var document = JsonDocument.Parse(published);
            var (name, major, _) = GetVersion(document.RootElement);
            var wireName = major == 1 ? name : $"{name}.v{major}";
            if (!string.Equals(fileName, wireName + ".openrpc.json", StringComparison.OrdinalIgnoreCase)) return null;
            if (document.RootElement.GetProperty("methods").EnumerateArray().Any(method => !GetText(method, "name").StartsWith(wireName + "/", StringComparison.Ordinal))) return null;
            return new ContractError(ContractError.Breaking, $"The project has no contract '{name}' {major}.x any more. This breaks programs that use it: restore it, or delete this file when it is no longer offered.", FindLine(published, ["\"title\":"]));
        }
        catch (Exception exception) when (IsUnreadable(exception))
        {
            return null;
        }
    }

    private static List<ContractError> Check(string published, string name, int major, int minor, int oldMinor, List<ContractChange> changes)
    {
        var breaking = changes.Where(static change => change.IsBreaking).ToList();
        if (breaking.Count > 0)
        {
            // Without the others, which would be new in the next major version anyway
            return breaking.ConvertAll(change => new ContractError(
                ContractError.Breaking,
                $"{char.ToUpperInvariant(change.Text[0])}{change.Text.Substring(1)}. This breaks programs that use '{name}' {major}.{oldMinor}: undo it, or keep this contract and add one with version {major + 1}. " +
                "When no program uses it yet, delete this file and build with -p:UpdateContracts=true.",
                FindLine(published, change.Place)));
        }

        if (minor < oldMinor || (minor == oldMinor && changes.Count > 0))
        {
            var needed = changes.Count > 0 ? oldMinor + 1 : oldMinor;
            var reason = changes.Count > 0 ? $"has changed since: {string.Join(", ", changes.Select(static change => change.Text))}" : $"cannot go back to {major}.{minor}";
            return [new ContractError(ContractError.NotPublished, $"'{name}' is published as {major}.{oldMinor} and {reason}. Set Minor = {needed} in the attribute of the contract.", FindLine(published, minor < oldMinor ? ["\"version\":"] : changes[0].Place))];
        }

        return [];
    }

    /// <summary>Gets the error of a file that this library has not written, or that a merge has damaged.</summary>
    /// <param name="expected">What the file should be, for the message.</param>
    /// <param name="exception">Why it could not be read.</param>
    public static ContractError CreateUnreadableError(string expected, Exception exception) => new(
        ContractError.Unreadable,
        $"This file is not {expected} that this library has written: {exception.Message} Restore it, or delete it and build with -p:UpdateContracts=true.",
        exception is JsonException { LineNumber: { } number } ? (int)number + 1 : 1);

    /// <summary>Gets whether reading a file failed because it is not a description of this library.</summary>
    public static bool IsUnreadable(Exception exception) => exception is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or OverflowException or ArgumentException;

    private static (string Name, int Major, int Minor) GetVersion(JsonElement contract)
    {
        var info = contract.GetProperty("info");
        var version = GetText(info, "version").Split('.');
        if (version.Length != 2) throw new FormatException("The version needs a major and a minor number.");
        return (GetText(info, "title"), int.Parse(version[0], NumberStyles.None, CultureInfo.InvariantCulture), int.Parse(version[1], NumberStyles.None, CultureInfo.InvariantCulture));
    }

    private static string GetText(JsonElement value, string name) => value.GetProperty(name).GetString() ?? throw new FormatException($"The member '{name}' is null.");

    /// <summary>Finds the line of the last text that comes after the ones before it. The file can have another format, then the line is less exact.</summary>
    public static int FindLine(string text, string[] place)
    {
        var position = 0;
        foreach (var item in place)
        {
            var next = text.IndexOf(item, position, StringComparison.Ordinal);
            if (next < 0) break;
            position = next;
        }

        return text.Take(position).Count(static c => c == '\n') + 1;
    }
}
