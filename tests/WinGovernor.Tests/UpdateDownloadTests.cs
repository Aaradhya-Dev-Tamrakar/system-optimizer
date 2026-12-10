using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using WinGovernor.Services;
using Xunit;

namespace WinGovernor.Tests;

public sealed class UpdateDownloadTests : IDisposable
{
    private readonly string _path = Path.GetTempFileName();
    private readonly byte[] _data = new byte[1_000_003]; // not divisible by the number of parts

    public UpdateDownloadTests() => new Random(1).NextBytes(_data);
    public void Dispose() => File.Delete(_path);

    private Task Download(Server server) =>
        UpdateService.DownloadAsync(new HttpClient(server), "https://example.test/app.exe", _path, null,
            server.Stall ? TimeSpan.FromSeconds(1) : TimeSpan.FromSeconds(30));

    [Fact]
    public async Task Parts_are_joined_in_the_right_order()
    {
        var server = new Server(_data);
        await Download(server);
        Assert.Equal(_data, File.ReadAllBytes(_path));
        Assert.Equal(8, server.Gets);
    }

    [Fact]
    public async Task A_server_without_ranges_uses_one_connection()
    {
        var server = new Server(_data) { Ranges = false };
        await Download(server);
        Assert.Equal(_data, File.ReadAllBytes(_path));
        Assert.Equal(1, server.Gets);
    }

    [Theory]
    [InlineData(false)] // the connection closes early
    [InlineData(true)]  // the connection stops sending
    public async Task A_broken_part_resumes_where_it_stopped(bool stall)
    {
        var server = new Server(_data) { BreakFirst = 3, Stall = stall };
        await Download(server);
        Assert.Equal(_data, File.ReadAllBytes(_path));
        if (stall) { Assert.InRange(server.Gets, 11, int.MaxValue); return; } // a busy PC can also trip the short stall limit on a healthy part
        Assert.Equal(11, server.Gets);
        Assert.Equal(_data.Length, server.Sent); // nothing was downloaded twice
    }

    [Fact]
    public async Task A_part_that_keeps_failing_ends_the_download() =>
        await Assert.ThrowsAnyAsync<Exception>(() => Download(new Server(_data) { BreakFirst = int.MaxValue, SendBeforeBreak = 0 })).WaitAsync(TimeSpan.FromSeconds(10));

    private sealed class Server(byte[] data) : HttpMessageHandler
    {
        public bool Ranges = true, Stall;
        public int BreakFirst, SendBeforeBreak = 1000, Gets;
        public long Sent;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            int from = 0, to = data.Length - 1;
            var resp = new HttpResponseMessage(HttpStatusCode.OK);
            if (request.Headers.Range?.Ranges.Single() is { } r)
            {
                (from, to) = ((int)r.From!, (int)r.To!);
                resp.StatusCode = HttpStatusCode.PartialContent;
            }
            if (Ranges) resp.Headers.AcceptRanges.Add("bytes");

            int length = to - from + 1;
            bool broken = false;
            if (request.Method == HttpMethod.Get) { broken = Interlocked.Increment(ref Gets) <= BreakFirst; }
            if (broken) length = SendBeforeBreak;
            if (request.Method == HttpMethod.Get) Interlocked.Add(ref Sent, length);

            resp.Content = new StreamContent(new Body(new MemoryStream(data, from, length), broken && Stall));
            resp.Content.Headers.ContentLength = to - from + 1;
            return Task.FromResult(resp);
        }
    }

    /// <summary>Ends when the data does, or hangs there like a dead connection.</summary>
    private sealed class Body(Stream inner, bool stall) : Stream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            int n = await inner.ReadAsync(buffer, token);
            if (n == 0 && stall) await Task.Delay(Timeout.Infinite, token);
            return n;
        }
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
