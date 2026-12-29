namespace Misi.Native.Core.Parity;

/// <summary>Only generated methods and the Gateway event channel can identify RPC targets.</summary>
public sealed partial class RemoteEndpoint
{
    public string Name { get; }
    public ParityMethodMode Mode { get; }

    private RemoteEndpoint(ParityMethod method) : this(method.Endpoint, method.Mode) { }

    private RemoteEndpoint(string name, ParityMethodMode mode)
    {
        Name = name;
        Mode = mode;
    }

    internal static readonly RemoteEndpoint Events = new("$events", ParityMethodMode.Stream);
    internal static readonly RemoteEndpoint EventResult = new("$events/result", ParityMethodMode.Unary);

    internal string RequireMode(ParityMethodMode expected) =>
        Mode == expected ? Name : throw new InvalidOperationException($"RPC {Name} requires {Mode}, received {expected}.");
}
