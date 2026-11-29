namespace BD.WTTS.Models;

public sealed class CredentialSessionSettings
{
    public string Target { get; set; } = string.Empty;

    public string SnapshotFile { get; set; } = "session.dpapi";

    public List<string>? JsonFiles { get; set; }

    public int RecoveryCopies { get; set; } = 3;
}

internal sealed class CredentialSessionCredential
{
    public string TargetName { get; set; } = string.Empty;

    public string? UserName { get; set; }

    public string? TargetAlias { get; set; }

    public string? Comment { get; set; }

    public uint Persist { get; set; }

    public byte[] Blob { get; set; } = [];
}

internal sealed class CredentialSessionSnapshot
{
    public int Version { get; set; } = 1;

    public string UniqueId { get; set; } = string.Empty;

    public CredentialSessionCredential Credential { get; set; } = new();

    public Dictionary<string, byte[]> AuthFiles { get; set; } = new(StringComparer.Ordinal);
}
