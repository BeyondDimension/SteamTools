// ReSharper disable once CheckNamespace
namespace BD.WTTS.Services.Implementation;

internal static class MacCertificateTrustHelper
{
    const string Sha256HashPrefix = "SHA-256 hash:";

    internal static bool ContainsSha256Hash(string securityOutput, string expectedSha256Hash)
    {
        if (string.IsNullOrWhiteSpace(securityOutput) || string.IsNullOrWhiteSpace(expectedSha256Hash))
            return false;

        var expected = expectedSha256Hash.Trim();
        foreach (var rawLine in securityOutput.Split('\n'))
        {
            var line = rawLine.Trim();
            if (!line.StartsWith(Sha256HashPrefix, StringComparison.OrdinalIgnoreCase))
                continue;

            var value = line[Sha256HashPrefix.Length..].Trim();
            if (string.Equals(value, expected, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    internal static bool? ParseAdminScriptOutput(string output) => output.Trim() switch
    {
        "ok" => true,
        "canceled" => null,
        _ => false,
    };
}
