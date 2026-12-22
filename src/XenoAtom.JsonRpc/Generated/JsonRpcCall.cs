// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace XenoAtom.JsonRpc.Generated;

/// <summary>
/// For generated code: a call that a service received. The generated code reads the parameters with <see cref="NextParameter"/> until it returns <see langword="false"/>, calls the service, and gives its task to one of the <c>Return</c> methods.
/// </summary>
public sealed class JsonRpcCall
{
    internal JsonRpcCall()
    {
    }

    /// <summary>Gets the token for the method of the service. It is cancelled when the caller cancels the call and when the connection ends.</summary>
    public CancellationToken CancellationToken => throw new NotImplementedException();

    /// <summary>
    /// Goes to the value of the next parameter, by name or by position.
    /// </summary>
    /// <param name="json">The reader. Before the first call it is before the first token of the parameters, later on the last token of a value.</param>
    /// <param name="seen">The parameters that were read, 0 before the first call.</param>
    /// <param name="index">The position of the parameter in the method.</param>
    /// <returns><see langword="false"/> after the last parameter. All those that are not optional were there.</returns>
    /// <exception cref="JsonException">A parameter is unknown, there twice or missing.</exception>
    public bool NextParameter(ref Utf8JsonReader json, ref uint seen, out int index) => throw new NotImplementedException();

    /// <summary>Answers without a result when the task ends.</summary>
    /// <param name="task">The task of the service.</param>
    public void Return(Task task) => throw new NotImplementedException();

    /// <summary>Answers without a result when the task ends.</summary>
    /// <param name="task">The task of the service.</param>
    public void Return(ValueTask task) => throw new NotImplementedException();

    /// <summary>Answers with the result of the task.</summary>
    /// <typeparam name="T">The type of the result.</typeparam>
    /// <param name="task">The task of the service.</param>
    /// <param name="type">Writes the result, from <see cref="JsonRpcTypes.ForAnswers"/>.</param>
    public void Return<T>(Task<T> task, JsonTypeInfo<T> type) => throw new NotImplementedException();

    /// <summary>Answers with the result of the task.</summary>
    /// <typeparam name="T">The type of the result.</typeparam>
    /// <param name="task">The task of the service.</param>
    /// <param name="type">Writes the result, from <see cref="JsonRpcTypes.ForAnswers"/>.</param>
    public void Return<T>(ValueTask<T> task, JsonTypeInfo<T> type) => throw new NotImplementedException();

    /// <summary>Answers with the values of a stream, as the caller asks for them.</summary>
    /// <typeparam name="T">The type of a value.</typeparam>
    /// <param name="values">The stream of the service.</param>
    /// <param name="type">Writes a value, from <see cref="JsonRpcTypes.ForAnswers"/>.</param>
    public void Return<T>(IAsyncEnumerable<T> values, JsonTypeInfo<T> type) => throw new NotImplementedException();
}
