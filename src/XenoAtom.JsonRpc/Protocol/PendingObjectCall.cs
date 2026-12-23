// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Text.Json;

namespace XenoAtom.JsonRpc;

/// <summary>A call whose result is an object with a connection of its own. See <see cref="JsonRpcObjectAttribute"/>.</summary>
internal sealed class PendingObjectCall<T>(IJsonRpcConnectionProvider provider, JsonRpcMethodInfo method, MessageBuffer message, JsonRpcContractInfo<T> type, CancellationToken cancellationToken)
    : PendingCall(provider, method, message, cancellationToken) where T : class, IAsyncDisposable
{
    private readonly TaskCompletionSource<T> _source = new(CallerContext.TaskOptions);

    internal Task<T> Task => _source.Task;

    protected override void SetResult(ReadOnlySpan<byte> json)
    {
        // Without attachments nothing can be taken. When this throws, the base class disposes what was taken.
        T? result = null;
        if (ReadIndex(json) is { } index) result = Connection!.OpenObject(type, JsonRpcAttachments.Take<IDisposable>(index));
        else if (!Method.HasNullableResult) throw new JsonException("The result is null.");

        if (Message.Attachments is null) Complete(result!);
        else CompleteAfterHold(result!);
    }

    private void CompleteAfterHold(T result) => EndAfterHold(() => Complete(result));

    private void Complete(T result)
    {
        using (CallerContext.Enter()) _source.SetResult(result);
    }

    protected override void SetException(JsonRpcException exception)
    {
        using (CallerContext.Enter()) _source.SetException(exception);
    }

    protected override void SetCanceled(CancellationToken token)
    {
        using (CallerContext.Enter()) _source.SetCanceled(token);
    }

    /// <summary>Reads the position of the attachment. Other members are ignored.</summary>
    /// <returns><see langword="null"/> for a <c>null</c>.</returns>
    private static int? ReadIndex(ReadOnlySpan<byte> json)
    {
        var reader = ErrorReader.CreateReader(json);
        reader.Read();
        if (reader.TokenType == JsonTokenType.Null) return null;
        if (reader.TokenType != JsonTokenType.StartObject) throw new JsonException("The result is no object.");
        int? index = null;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            var isIndex = Utf8Text.EqualsText(ref reader, "$object"u8);
            reader.Read();
            if (isIndex) index = reader.GetInt32();
            else reader.Skip();
        }
        return index ?? throw new JsonException("The result has no member $object.");
    }
}
