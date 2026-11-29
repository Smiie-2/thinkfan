using System.IO.Pipes;

namespace ThinkFan.Ipc;

public static class IpcPipe
{
    public const string PipeName = "thinkfan-service-v1";

    public static NamedPipeServerStream CreateServer(int maxServerInstances = 1) =>
        new(PipeName, PipeDirection.InOut, maxServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

    public static NamedPipeClientStream CreateClient(string serverName = ".") =>
        new(serverName, PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);

    public static ValueTask<IpcMessage?> ReadMessageAsync(Stream connectedPipe, int maxLineBytes = MessageCodec.DefaultMaxLineBytes, CancellationToken cancellationToken = default) =>
        MessageCodec.ReadAsync(connectedPipe, maxLineBytes, cancellationToken);

    public static ValueTask WriteMessageAsync(Stream connectedPipe, IpcMessage message, CancellationToken cancellationToken = default) =>
        MessageCodec.WriteAsync(connectedPipe, message, cancellationToken);
}
