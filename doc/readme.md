# XenoAtom.JsonRpc documentation

JSON-RPC is a small standard for calls between programs. The caller sends a JSON text with the name of a method and its parameters, and gets a JSON text with the result or an error. With this library you write a C# interface instead, and never see the JSON.

| Word | Meaning |
| :--- | :--- |
| Contract | A C# interface with a `[JsonRpcContract]`. Both sides know it. |
| Service | An object that implements the interface and does the work |
| Client | A generated object that implements the same interface and sends each call to the service |
| Connection | A `JsonRpcConnection`. There is one on each side, and each can have services and clients. |
| Object | An instance that a method of the service has returned. It stays in the service, and has a connection of its own. |
| Transport | What carries the messages between two connections, for example a WebSocket |

## Pages

Start with the [quick start](../readme.md#-quick-start). Then read the first two pages, and the others when you need them.

1. [Contracts](contracts.md): write the interface and its types.
2. [Connections](connections.md): serve and call a contract, and what happens when something goes wrong.
3. [Transports](transports.md): connect two processes or two computers.
4. [Contract files](contract-files.md): publish a contract and change it without breaking its clients.
5. [Schemas of records](schemas.md): describe JSON that is not a message, such as the settings of a program.
6. [Messages](messages.md): write the other side in another language.
