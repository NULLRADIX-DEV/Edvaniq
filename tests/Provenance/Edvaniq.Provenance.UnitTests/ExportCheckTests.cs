using System.Buffers.Text;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Edvaniq.Provenance.UnitTests;

// #1420: an export passes only with exactly the files it was signed with.
public sealed class ExportCheckTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 27, 10, 15, 0, TimeSpan.Zero);

    private readonly ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly SortedDictionary<string, byte[]> files = new(StringComparer.Ordinal)
    {
        ["content.html"] = "<p>Zellen</p>"u8.ToArray(),
        ["content.json"] = "{}"u8.ToArray(),
        ["files/a.pdf"] = [1, 2, 3],
    };

    public ExportCheckTests()
    {
        var origin = ExportOrigin.Of("content", Now.UtcDateTime, [.. files.Select(file => new ExportedFile(file.Key, Convert.ToHexStringLower(SHA256.HashData(file.Value))))], ["topicSummary.text"]).ToJson();
        files[ExportOrigin.FileName] = origin;
        files[ExportSignature.FileName] = Signed(ExportSignature.TextToSign("key-1", Now, origin));
    }

    public void Dispose() => key.Dispose();

    [Fact]
    public async Task UntouchedExport_IsGenuine()
    {
        var result = await CheckAsync();

        Assert.Equal(ExportVerdict.Genuine, result.Verdict);
        Assert.Equal(("content", Now), (result.Origin!.Service, result.SignedAt!.Value));
        Assert.Empty(result.Differences!);
    }

    [Theory]
    [InlineData("content.html")]
    [InlineData("content.json")]
    [InlineData("files/a.pdf")]
    public async Task OneChangedByte_IsFound(string name)
    {
        files[name][^1] ^= 1;

        await AssertDiffersAsync(name);
    }

    [Theory]
    [InlineData("content.html")]
    [InlineData("files/a.pdf")]
    public async Task RemovedFile_IsFound(string name)
    {
        files.Remove(name);

        await AssertDiffersAsync(name);
    }

    [Theory]
    [InlineData("new.txt")]
    [InlineData("files/b.pdf")]
    [InlineData("Content.html")]
    [InlineData("files/Herkunft.json")]
    public async Task AddedFile_IsFound(string name)
    {
        files[name] = [];

        await AssertDiffersAsync(name);
    }

    // Two entries of one name, a program may show either.
    [Fact]
    public async Task SecondEntryOfTheSameName_IsFound()
    {
        var result = await CheckAsync(extra: ("content.html", files["content.html"]));

        Assert.Equal(ExportVerdict.FilesDiffer, result.Verdict);
        Assert.Equal(["content.html"], result.Differences!);
        Assert.Equal(ExportVerdict.NoExport, (await CheckAsync(extra: (ExportOrigin.FileName, files[ExportOrigin.FileName]))).Verdict);
        Assert.Equal(ExportVerdict.WrongSignature, (await CheckAsync(extra: (ExportSignature.FileName, files[ExportSignature.FileName]))).Verdict);
    }

    // Changing the file and its hash in the list doesn't help.
    [Fact]
    public async Task ListThatFitsAChangedFile_HasTheWrongSignature()
    {
        files["content.json"] = "[]"u8.ToArray();
        files[ExportOrigin.FileName] = ExportOrigin.Of("content", Now.UtcDateTime, [new("content.json", Convert.ToHexStringLower(SHA256.HashData("[]"u8)))], []).ToJson();
        Assert.Equal(ExportVerdict.WrongSignature, (await CheckAsync()).Verdict);

        var parts = Encoding.ASCII.GetString(files[ExportSignature.FileName]).Split('.');
        files[ExportSignature.FileName] = Encoding.ASCII.GetBytes($"{parts[0]}.{Base64Url.EncodeToString(files[ExportOrigin.FileName])}.{parts[2]}");
        Assert.Equal(ExportVerdict.WrongSignature, (await CheckAsync()).Verdict);
    }

    // Each one signed with the right key, only the header is off.
    [Theory]
    [InlineData("""{"alg":"none","typ":"edvaniq-export+jws","kid":"key-1","iat":1}""")]
    [InlineData("""{"alg":"HS256","typ":"edvaniq-export+jws","kid":"key-1","iat":1}""")]
    [InlineData("""{"alg":"ES256","typ":"at+jwt","kid":"key-1","iat":1}""")]
    [InlineData("""{"alg":"ES256","typ":"edvaniq-export+jws","kid":"key-1","iat":1,"jwk":{}}""")]
    [InlineData("""{"alg":"ES256","alg":"ES256","typ":"edvaniq-export+jws","kid":"key-1","iat":1}""")]
    [InlineData("""{"alg":"ES256","typ":"edvaniq-export+jws","kid":"key-1"}""")]
    [InlineData("no json")]
    public async Task OtherHeader_IsRefused(string header)
    {
        files[ExportSignature.FileName] = Signed($"{Base64Url.EncodeToString(Encoding.UTF8.GetBytes(header))}.{Base64Url.EncodeToString(files[ExportOrigin.FileName])}");

        Assert.Equal(ExportVerdict.WrongSignature, (await CheckAsync()).Verdict);
    }

    [Fact]
    public async Task KeyNobodyTrusts_IsRefused_HoweverWellItSigned()
    {
        files[ExportSignature.FileName] = Signed(ExportSignature.TextToSign("key-2", Now, files[ExportOrigin.FileName]));

        Assert.Equal(ExportVerdict.UnknownKey, (await CheckAsync()).Verdict);
    }

    [Fact]
    public async Task SignatureOfAnotherKey_UnderATrustedId_IsWrong()
    {
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var text = ExportSignature.TextToSign("key-1", Now, files[ExportOrigin.FileName]);
        files[ExportSignature.FileName] = Encoding.ASCII.GetBytes(ExportSignature.Join(text, other.SignData(Encoding.ASCII.GetBytes(text), HashAlgorithmName.SHA256)));

        Assert.Equal(ExportVerdict.WrongSignature, (await CheckAsync()).Verdict);
    }

    [Fact]
    public async Task WithoutSignatureOrList_ItSaysSo()
    {
        files.Remove(ExportSignature.FileName);
        Assert.Equal(ExportVerdict.Unsigned, (await CheckAsync()).Verdict);

        files.Remove(ExportOrigin.FileName);
        Assert.Equal(ExportVerdict.NoExport, (await CheckAsync()).Verdict);
        Assert.Equal(ExportVerdict.NoExport, (await ExportCheck.RunAsync(new MemoryStream([1, 2, 3]), [], VerifyAsync)).Verdict);
    }

    private byte[] Signed(string text) =>
        Encoding.ASCII.GetBytes(ExportSignature.Join(text, key.SignData(Encoding.ASCII.GetBytes(text), HashAlgorithmName.SHA256)));

    private async Task AssertDiffersAsync(string name)
    {
        var result = await CheckAsync();

        Assert.Equal(ExportVerdict.FilesDiffer, result.Verdict);
        Assert.Equal([name], result.Differences!);
    }

    private async Task<ExportCheckResult> CheckAsync((string Name, byte[] Content)? extra = null)
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in files.Select(file => (file.Key, file.Value)).Concat(extra is { } more ? [more] : []))
            {
                using var target = zip.CreateEntry(name).Open();
                target.Write(content);
            }
        }

        return await ExportCheck.RunAsync(output, [new ExportKey("key-1", "x", "y")], VerifyAsync);
    }

    private ValueTask<bool> VerifyAsync(ExportKey trusted, byte[] content, byte[] signature) =>
        ValueTask.FromResult(key.VerifyData(content, signature, HashAlgorithmName.SHA256));
}