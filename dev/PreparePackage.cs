#:property RuntimeIdentifiers=linux-x64;osx-arm64

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

// Run from the repository root: dotnet run --file dev/PreparePackage.cs
var root = Directory.GetCurrentDirectory();
if (!File.Exists(Path.Combine(root, "Corfedo.Client.slnx"))) throw new InvalidOperationException("Run from the SDK repository root.");
var excluded = new HashSet<string>([".git", ".idea", ".local", "artifacts", "bin", "obj", "TestResults"], StringComparer.Ordinal);
var files = Directory.EnumerateFiles(root, "*", new EnumerationOptions
{
    RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint
}).Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
    .Where(path => !path.Split('/').Any(excluded.Contains)).Order(StringComparer.Ordinal).ToArray();
var sourceIdentity = Digest(files);
var locks = files.Where(path => path.EndsWith("packages.lock.json", StringComparison.Ordinal)).ToArray();
var lockIdentity = Digest(locks);
var version = "0.1.0-preview.s" + sourceIdentity[..16];
var output = Path.Combine(root, "artifacts", "packages", version);
var package = Path.Combine(output, $"Corfedo.Client.{version}.nupkg");
var integrationPackage = Path.Combine(output, $"Corfedo.Extensions.AI.{version}.nupkg");
var manifestPath = Path.Combine(output, "manifest.json");
if (Directory.Exists(output))
{
    var manifest = JsonSerializer.Deserialize(File.ReadAllBytes(manifestPath), PackageJson.Default.PackageManifest)
        ?? throw new InvalidOperationException("Existing package manifest is invalid.");
    if (manifest.SourceIdentity != sourceIdentity
        || manifest.PackageSha256 != Hash(File.ReadAllBytes(package))
        || manifest.IntegrationPackageSha256 != Hash(File.ReadAllBytes(integrationPackage)))
        throw new InvalidOperationException("Existing package identity does not match; package versions are immutable.");
    Console.WriteLine(package);
    Console.WriteLine(integrationPackage);
    return;
}
await Run("dotnet", ["restore", "Corfedo.Client.slnx", "--locked-mode"]);
Directory.CreateDirectory(output);
await Run("dotnet", ["pack", "src/Corfedo.Client", "--no-restore", "-c", "Release", "-p:Version=" + version, "-p:PackageVersion=" + version, "-o", output]);
await Run("dotnet", ["pack", "src/Corfedo.Extensions.AI", "--no-restore", "-c", "Release", "-p:Version=" + version, "-p:PackageVersion=" + version, "-o", output]);
var manifestValue = new PackageManifest("Corfedo.Client", version, true, sourceIdentity,
    "sha256-of-sorted-relative-path-and-content-hash", lockIdentity,
    Hash(File.ReadAllBytes(Path.Combine(root, "contracts", "api-v1.json"))),
    Hash(File.ReadAllBytes(package)), Hash(File.ReadAllBytes(integrationPackage)), files, false, false);
await File.WriteAllTextAsync(manifestPath, JsonSerializer.Serialize(manifestValue, PackageJson.Default.PackageManifest) + "\n");
Console.WriteLine(package);
Console.WriteLine(integrationPackage);

string Digest(IEnumerable<string> paths)
{
    using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    foreach (var path in paths)
        digest.AppendData(Encoding.UTF8.GetBytes(path + "\0" + Hash(File.ReadAllBytes(Path.Combine(root, path))) + "\n"));
    return Convert.ToHexStringLower(digest.GetHashAndReset());
}
static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
static async Task Run(string executable, string[] arguments)
{
    var start = new ProcessStartInfo(executable) { UseShellExecute = false };
    foreach (var argument in arguments) start.ArgumentList.Add(argument);
    using var process = Process.Start(start) ?? throw new InvalidOperationException("Build process did not start.");
    await process.WaitForExitAsync();
    if (process.ExitCode != 0) throw new InvalidOperationException("Package build failed.");
}

internal sealed record PackageManifest(string PackageId, string Version, bool DevelopmentPreview,
    string SourceIdentity, string SourceIdentityKind, string LockIdentity, string ContractSha256,
    string PackageSha256, string IntegrationPackageSha256, string[] SourceFiles, bool LiveIssuerVerified, bool PlatformLocalhostRegistrationRequired);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(PackageManifest))]
internal partial class PackageJson : JsonSerializerContext;
