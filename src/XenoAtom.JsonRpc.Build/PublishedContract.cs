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
/// An error in a published contract.
/// </summary>
internal sealed class ContractError(string code, string message, int line)
{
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
/// <item><description><c>JRPC101</c>: a change that breaks programs. One error for each change.</description></item>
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
            if (oldName != name || oldMajor != major) return [new ContractError("JRPC103", $"This file describes '{oldName}' {oldMajor}.{oldMinor}, but its name is that of '{name}' {major}.{minor}.", 1)];
            return Check(published, name, major, minor, oldMinor, ContractComparer.Compare(oldDocument.RootElement, newDocument.RootElement));
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or ArgumentException)
        {
            // Not written by this library, or a merge that went wrong
            var line = exception is JsonException { LineNumber: { } number } ? (int)number + 1 : 1;
            return [new ContractError("JRPC103", $"This file is not a description of '{name}' that this library has written: {exception.Message} Restore it, or delete it and build with -p:UpdateContracts=true.", line)];
        }
        finally
        {
            oldDocument?.Dispose();
        }
    }

    private static List<ContractError> Check(string published, string name, int major, int minor, int oldMinor, List<ContractChange> changes)
    {
        var breaking = changes.Where(static change => change.IsBreaking).ToList();
        if (breaking.Count > 0)
        {
            // Without the others, which would be new in the next major version anyway
            return breaking.ConvertAll(change => new ContractError(
                "JRPC101",
                $"{char.ToUpperInvariant(change.Text[0])}{change.Text.Substring(1)}. This breaks programs that use '{name}' {major}.{oldMinor}: undo it, or keep this contract and add one with version {major + 1}. " +
                "When no program uses it yet, delete this file and build with -p:UpdateContracts=true.",
                FindLine(published, change.Place)));
        }

        if (minor < oldMinor || (minor == oldMinor && changes.Count > 0))
        {
            var needed = changes.Count > 0 ? oldMinor + 1 : oldMinor;
            var reason = changes.Count > 0 ? $"has changed since: {string.Join(", ", changes.Select(static change => change.Text))}" : $"cannot go back to {major}.{minor}";
            return [new ContractError("JRPC102", $"'{name}' is published as {major}.{oldMinor} and {reason}. Set Minor = {needed} in the attribute of the contract.", FindLine(published, minor < oldMinor ? ["\"version\":"] : changes[0].Place))];
        }

        return [];
    }

    private static (string Name, int Major, int Minor) GetVersion(JsonElement contract)
    {
        var info = contract.GetProperty("info");
        var version = info.GetProperty("version").GetString()!.Split('.');
        if (version.Length != 2) throw new FormatException("The version needs a major and a minor number.");
        return (info.GetProperty("title").GetString()!, int.Parse(version[0], NumberStyles.None, CultureInfo.InvariantCulture), int.Parse(version[1], NumberStyles.None, CultureInfo.InvariantCulture));
    }

    /// <summary>Finds the line of the last text that comes after the ones before it. The file can have another format, then the line is less exact.</summary>
    private static int FindLine(string text, string[] place)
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
