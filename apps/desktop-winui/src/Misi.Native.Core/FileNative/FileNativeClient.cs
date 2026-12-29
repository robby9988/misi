using Misi.Native.Core.Experience;
using Misi.Native.Core.Parity;
using Misi.Native.Core.Protocol;

namespace Misi.Native.Core.FileNative;

public sealed record FolderEntry(string Name, string Path, bool Hidden);
public sealed record FolderListing(string Path, string Home, FolderEntry[] Crumbs, FolderEntry[] Entries, bool Truncated);
public sealed record FileMatch(string Path, string Kind);
public sealed record SessionMatch(string SessionId, string Label, string Mention, string? DisplayTitle, string? Cwd);
public sealed record FileHandler(string Id, string Name, bool Default);

/// <summary>Host folder selection, session references and desktop file handlers.</summary>
public sealed class FileNativeClient(DshRpcClient rpc)
{
    private async Task<T> Read<T>(RemoteEndpoint method, object args, CancellationToken token) where T : class =>
        await rpc.CallAsync<T>(method, args, token) ?? throw new InvalidDataException(method.Name);

    public Task<string?> PickAsync(CancellationToken token) =>
        rpc.CallAsync<string>(RemoteEndpoint.DirectoryPicker.Pick, new { }, token);

    public Task<FolderListing> ListAsync(string? path, CancellationToken token) =>
        Read<FolderListing>(RemoteEndpoint.DirectoryPicker.List, path is null ? new { } : new { path }, token);

    public async Task<FolderListing> CreateAsync(string path, string name, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name.IndexOfAny(['/', '\\']) >= 0)
            throw new ArgumentException(AppStrings.Current[AppStringKeys.NativeEnterASingleFolderNameText], nameof(name));
        var created = await Read<string>(RemoteEndpoint.DirectoryPicker.CreateDirectory, new { path, name }, token);
        if (string.IsNullOrWhiteSpace(created)) throw new InvalidDataException();
        var listing = await ListAsync(created, token);
        if (listing.Path != created) throw new InvalidDataException(AppStrings.Current[AppStringKeys.NativeCreatedFolderMismatch]);
        return listing;
    }

    public Task<FileMatch[]> FilesAsync(string agentId, string query, CancellationToken token) =>
        Read<FileMatch[]>(RemoteEndpoint.FileReferences.List, new { agentId, query }, token);

    public Task<SessionMatch[]> SessionsAsync(string agentId, string query, CancellationToken token) =>
        Read<SessionMatch[]>(RemoteEndpoint.SessionReferenceResolver.Candidates, new { agentId, query }, token);

    public async Task<bool> CanOpenAsync(CancellationToken token) =>
        (await rpc.CallRawAsync(RemoteEndpoint.Session.CanOpenWorkspacePath, new { }, token)).GetBoolean();

    public Task<FileHandler[]> ApplicationsAsync(string path, CancellationToken token) =>
        Read<FileHandler[]>(RemoteEndpoint.Session.WorkspacePathApplications, new { request = new { path } }, token);
}
