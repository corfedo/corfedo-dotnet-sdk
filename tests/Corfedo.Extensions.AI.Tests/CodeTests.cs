using System.Text;
using Corfedo.Client.Models;
using Corfedo.Client.Serialization;
using Corfedo.Client.Tests;
using Xunit;

namespace Corfedo.Extensions.AI.Tests;

public class CodeTests
{
    private const string Current = "fedcba9876543210fedcba9876543210fedcba98";

    [Theory]
    [InlineData("EFBBBF41", 4, "utf-8", "\uFEFFA", false)]
    [InlineData("41E282", 4, "utf-8", "A", true)]
    [InlineData("E282", 3, "utf-8", "", true)]
    [InlineData("41E282", 3, "unsupported", null, false)]
    [InlineData("0041", 2, "unsupported", null, false)]
    [InlineData("FF41", 2, "unsupported", null, false)]
    [InlineData("8241", 2, "unsupported", null, false)]
    [InlineData("41E080", 4, "unsupported", null, false)]
    public async Task FileEncodingUsesStrictCanonicalRanges(string hex, ulong size, string encoding, string? text, bool truncated)
    {
        using var client = await ToolsFixture.Open(async (request, ct) =>
        {
            var input = CorfedoWire.ParseReadCodeFile(await request.Content!.ReadAsByteArrayAsync(ct));
            Assert.Equal(Fixtures.Repository, input.Repository); Assert.Equal(Fixtures.Path, input.Path); Assert.Equal(32768, input.MaximumBytes);
            var content = Convert.FromHexString(hex);
            return Fixtures.Response(CorfedoWire.Serialize(new CodeFileResult { Repository = Fixtures.Repository, Path = Fixtures.Path,
                Revision = Fixtures.Revision, Status = CodeReadStatus.Found, Content = content, FileSizeBytes = size,
                Bytes = new() { Start = 0, End = (ulong)content.Length }, Lines = new() { Start = 1, End = 1 }, LineCount = 1 }));
        });
        var result = await ToolsFixture.Invoke(ToolsFixture.Tool(client, "read_file"), "{" + ToolsFixture.Address + "}");
        Assert.Equal(encoding, result.GetProperty("encoding").GetString());
        Assert.Equal(Fixtures.Revision, result.GetProperty("revision").GetString());
        Assert.False(result.TryGetProperty("bytes", out _));
        if (text is null) Assert.False(result.TryGetProperty("text", out _)); else Assert.Equal(text, result.GetProperty("text").GetString());
        Assert.Equal(truncated, result.TryGetProperty("truncated", out var value) && value.GetBoolean());
    }

    // Lines are the returned bytes' 1-based inclusive lines; a deferred UTF-8 tail moves the end line back
    // when it starts a new line or when nothing remains. A cut read continues at nextLine.
    [Theory]
    [InlineData("410A42", 4u, 4u, null)]
    [InlineData("410AE282", 4u, 3u, 4u)]
    [InlineData("41E282", 3u, 3u, 4u)]
    [InlineData("E282", 3u, 2u, 4u)]
    public async Task FileLinesFollowTheReturnedBytes(string hex, uint engineEnd, uint end, uint? nextLine)
    {
        using var client = await ToolsFixture.Open((_, _) =>
        {
            var content = Convert.FromHexString(hex);
            return Task.FromResult(Fixtures.Response(CorfedoWire.Serialize(new CodeFileResult { Repository = Fixtures.Repository, Path = Fixtures.Path,
                Revision = Fixtures.Revision, Status = CodeReadStatus.Found, Content = content, FileSizeBytes = 100,
                Bytes = new() { Start = 0, End = (ulong)content.Length }, Lines = new() { Start = 3, End = engineEnd }, LineCount = 9 })));
        });
        var result = await ToolsFixture.Invoke(ToolsFixture.Tool(client, "read_file"), "{" + ToolsFixture.Address + "}");
        Assert.Equal([3u, end], result.GetProperty("lines").EnumerateArray().Select(line => line.GetUInt32()));
        Assert.Equal(9u, result.GetProperty("lineCount").GetUInt32());
        Assert.Equal(nextLine, result.TryGetProperty("nextLine", out var next) ? next.GetUInt32() : (uint?)null);
    }

    // Without bounds the read starts at line 1; endLine alone reads from line 1; startLine - 1 is an empty range.
    [Theory]
    [InlineData("", 1u, null, null)]
    [InlineData(",\"startLine\":4", 4u, null, null)]
    [InlineData(",\"startLine\":4,\"endLine\":6", 4u, 6u, null)]
    [InlineData(",\"endLine\":6", 1u, 6u, null)]
    [InlineData(",\"startLine\":7,\"endLine\":6", 7u, 6u, null)]
    [InlineData(",\"startLine\":8,\"endLine\":6", null, null, "InvalidArguments")]
    [InlineData(",\"startLine\":0", null, null, "InvalidArguments")]
    public async Task FileLineRangesMapToTheRequest(string bounds, uint? start, uint? end, string? error)
    {
        var requests = new List<ReadCodeFile>();
        using var client = await ToolsFixture.Open(async (request, ct) =>
        {
            requests.Add(CorfedoWire.ParseReadCodeFile(await request.Content!.ReadAsByteArrayAsync(ct)));
            return Fixtures.Response(CorfedoWire.Serialize(new CodeFileResult { Repository = Fixtures.Repository, Path = Fixtures.Path,
                Revision = Fixtures.Revision, Status = CodeReadStatus.Found, FileSizeBytes = 0, Bytes = new() { Start = 0, End = 0 },
                Lines = new() { Start = 1, End = 0 } }));
        });
        var invocation = ToolsFixture.Invoke(ToolsFixture.Tool(client, "read_file"), "{" + ToolsFixture.Address + bounds + "}");
        if (error is not null)
        {
            Assert.Equal(error, (await Assert.ThrowsAsync<CorfedoAIToolException>(() => invocation)).Code);
            Assert.Empty(requests);
            return;
        }
        await invocation;
        var read = Assert.Single(requests);
        Assert.Equal(32768, read.MaximumBytes); Assert.Null(read.Revision); Assert.Null(read.Bytes);
        Assert.Equal(start, read.Lines!.Start); Assert.Equal(end, read.Lines.End);
    }

    [Fact]
    public async Task StaleReadReportsTheCurrentRevisionWithoutText()
    {
        using var client = await ToolsFixture.Open(async (request, ct) =>
        {
            var input = CorfedoWire.ParseReadCodeFile(await request.Content!.ReadAsByteArrayAsync(ct));
            Assert.Equal(100u, input.Lines!.Start); Assert.Equal(120u, input.Lines.End); Assert.Equal(20, input.MaximumBytes);
            return Fixtures.Response(CorfedoWire.Serialize(new CodeFileResult { Repository = Fixtures.Repository, Path = Fixtures.Path,
                Status = CodeReadStatus.Stale, CurrentRevision = Current }));
        });
        var result = await ToolsFixture.Invoke(ToolsFixture.Tool(client, "read_file"), "{" + ToolsFixture.Address + ",\"startLine\":100,\"endLine\":120,\"maxBytes\":20}");
        Assert.Equal(["currentRevision", "path", "repo", "status"], result.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal("stale", result.GetProperty("status").GetString());
        Assert.Equal(Fixtures.Repository, result.GetProperty("repo").GetString());
        Assert.Equal(Current, result.GetProperty("currentRevision").GetString());
    }

    [Fact]
    public async Task TreeSymbolsAndChunksReturnRevisionsLinesReasonsAndNext()
    {
        using var client = await ToolsFixture.Open(async (request, ct) =>
        {
            var bytes = await request.Content!.ReadAsByteArrayAsync(ct);
            return Fixtures.Response(request.RequestUri!.AbsolutePath.Split('/').Last() switch
            {
                "tree" => Tree(bytes), "symbols" => Symbols(bytes), "chunks" => Chunks(bytes), _ => throw new Exception("Unknown route")
            });
        });
        byte[] Tree(byte[] bytes)
        {
            var args = CorfedoWire.ParseListCodeTree(bytes);
            Assert.Equal(Fixtures.Repository, args.Repository); Assert.Null(args.Revision);
            Assert.Equal(200, args.PageSize); Assert.Equal("src", args.Directory); Assert.Equal("in", args.Continuation);
            return CorfedoWire.Serialize(new CodeTreePage { Repository = Fixtures.Repository, Revision = Fixtures.Revision, Status = CodeReadStatus.Found, Continuation = "out",
                Entries = [new() { Path = "src/lib", Directory = true }, new() { Path = "src/a.cs", Directory = false, SizeBytes = 0 }] });
        }
        byte[] Symbols(byte[] bytes)
        {
            var args = CorfedoWire.ParseListCodeSymbols(bytes);
            Assert.Equal(Fixtures.Repository, args.Repository); Assert.Equal(Fixtures.Path, args.Path); Assert.Null(args.Revision);
            Assert.Equal(200, args.PageSize); Assert.Equal("in", args.Continuation);
            return CorfedoWire.Serialize(new CodeSymbolPage { Repository = Fixtures.Repository, Path = Fixtures.Path, Revision = Fixtures.Revision,
                Status = CodeReadStatus.Found, Continuation = "out",
                Symbols = [new() { Id = 0, Name = "Run", Kind = CodeSymbolKind.Method, Bytes = new() { Start = 0, End = 5 }, Lines = new() { Start = 1, End = 3 } }],
                Execution = new() { WorkUnits = 1, PartialReasons = [SearchPartialReason.WorkLimit] } });
        }
        byte[] Chunks(byte[] bytes)
        {
            var args = CorfedoWire.ParseReadCodeChunks(bytes);
            Assert.Equal(Fixtures.Repository, args.Repository); Assert.Equal(Fixtures.Path, args.Path); Assert.Null(args.Revision);
            Assert.Equal(0, args.ContextLines); Assert.Equal(2ul, args.Spans.Single().Start);
            Assert.Null(args.MaximumBytes); Assert.Null(args.MaximumChunks);
            return CorfedoWire.Serialize(new CodeChunkResult { Repository = Fixtures.Repository, Path = Fixtures.Path, Revision = Fixtures.Revision,
                Status = CodeReadStatus.Found, Truncated = true,
                Chunks = [new() { Bytes = new() { Start = 0, End = 5 }, Lines = new() { Start = 1, End = 3 }, Content = "text" }] });
        }
        var tree = await ToolsFixture.Invoke(ToolsFixture.Tool(client, "list_tree"), $"{{\"repo\":\"{Fixtures.Repository}\",\"dir\":\"src\",\"limit\":200,\"next\":\"in\"}}");
        Assert.Equal(Fixtures.Revision, tree.GetProperty("revision").GetString()); Assert.Equal("src", tree.GetProperty("dir").GetString());
        Assert.Equal("lib", tree.GetProperty("dirs")[0].GetString());
        var file = tree.GetProperty("files")[0];
        Assert.Equal("a.cs", file.GetProperty("name").GetString()); Assert.Equal(0ul, file.GetProperty("size").GetUInt64());
        Assert.Equal("out", tree.GetProperty("next").GetString());
        var symbols = await ToolsFixture.Invoke(ToolsFixture.Tool(client, "list_file_symbols"), "{" + ToolsFixture.Address + ",\"limit\":200,\"next\":\"in\"}");
        var symbol = symbols.GetProperty("symbols")[0];
        Assert.Equal(0u, symbol.GetProperty("id").GetUInt32()); Assert.Equal("method", symbol.GetProperty("kind").GetString());
        Assert.Equal([1u, 3u], symbol.GetProperty("lines").EnumerateArray().Select(line => line.GetUInt32()));
        Assert.False(symbol.TryGetProperty("bytes", out _));
        Assert.Equal(Fixtures.Revision, symbols.GetProperty("revision").GetString());
        Assert.Equal("workLimit", symbols.GetProperty("reasons")[0].GetString()); Assert.Equal("out", symbols.GetProperty("next").GetString());
        var chunks = await ToolsFixture.Invoke(ToolsFixture.Tool(client, "read_chunks"), "{" + ToolsFixture.Address + ",\"spans\":[[2,3]],\"contextLines\":0}");
        var chunk = chunks.GetProperty("chunks")[0];
        Assert.Equal("text", chunk.GetProperty("text").GetString());
        Assert.Equal([1u, 3u], chunk.GetProperty("lines").EnumerateArray().Select(line => line.GetUInt32()));
        Assert.Equal([0ul, 5ul], chunk.GetProperty("bytes").EnumerateArray().Select(value => value.GetUInt64()));
        Assert.Equal(Fixtures.Revision, chunks.GetProperty("revision").GetString()); Assert.True(chunks.GetProperty("truncated").GetBoolean());
    }

    // A continuation whose build is no longer retained answers stale with the current revision, no entries and no next.
    [Fact]
    public async Task StalePagesCarryTheCurrentRevisionAndNoContinuation()
    {
        using var client = await ToolsFixture.Open((request, _) => Task.FromResult(Fixtures.Response(request.RequestUri!.AbsolutePath.EndsWith("/tree", StringComparison.Ordinal)
            ? CorfedoWire.Serialize(new CodeTreePage { Repository = Fixtures.Repository, Status = CodeReadStatus.Stale, CurrentRevision = Current })
            : CorfedoWire.Serialize(new CodeSymbolPage { Repository = Fixtures.Repository, Path = Fixtures.Path, Status = CodeReadStatus.Stale, CurrentRevision = Current }))));
        var tree = await ToolsFixture.Invoke(ToolsFixture.Tool(client, "list_tree"), $"{{\"repo\":\"{Fixtures.Repository}\",\"next\":\"in\"}}");
        Assert.Equal(["currentRevision", "dir", "status"], tree.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal("stale", tree.GetProperty("status").GetString()); Assert.Equal(Current, tree.GetProperty("currentRevision").GetString());
        var symbols = await ToolsFixture.Invoke(ToolsFixture.Tool(client, "list_file_symbols"), "{" + ToolsFixture.Address + ",\"next\":\"in\"}");
        Assert.Equal(["currentRevision", "status"], symbols.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(Current, symbols.GetProperty("currentRevision").GetString());
    }
}
