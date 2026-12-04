using WonderBuild.Core.History;

namespace WonderBuild.Core.Tests.History;

public sealed class TaskAttachmentLoadingTests
{
    private readonly EphemeralInMemorySessionRepository _repo = new();
    private readonly SessionHistoryService _service;

    public TaskAttachmentLoadingTests()
    {
        _service = new SessionHistoryService(_repo);
    }

    private static TaskRecord TaskWith(IReadOnlyList<TaskAttachmentRecord>? attachments) => new()
    {
        Id = Guid.NewGuid(),
        SessionId = Guid.NewGuid(),
        Sequence = 1,
        Title = "t",
        UserPrompt = "p",
        StartedAtUtc = DateTime.UtcNow,
        Status = TaskRunStatus.Completed,
        PromptType = "Task",
        Attachments = attachments
    };

    private async Task<TaskAttachmentRecord> SavedAttachment(string name, string mime, AttachmentKind kind, byte[] bytes, int tokens)
    {
        string hash = await _repo.SaveBlobAsync(Convert.ToBase64String(bytes));
        return new TaskAttachmentRecord(name, mime, kind, bytes.Length, hash, tokens);
    }

    [Fact]
    public async Task TwoAttachments_RoundTripMetadataOrderAndBytes()
    {
        byte[] first = { 1, 2, 3, 250, 255, 0 };
        byte[] second = System.Text.Encoding.UTF8.GetBytes("hello attachment");
        var task = TaskWith(new[]
        {
            await SavedAttachment("a.png", "image/png", AttachmentKind.Image, first, 11),
            await SavedAttachment("b.txt", "text/plain", AttachmentKind.TextFile, second, 22)
        });

        var loaded = await _service.LoadTaskAttachmentsAsync(task);

        Assert.Equal(new[] { "a.png", "b.txt" }, loaded.Select(a => a.FileName));
        Assert.Equal(new[] { "image/png", "text/plain" }, loaded.Select(a => a.MimeType));
        Assert.Equal(new[] { AttachmentKind.Image, AttachmentKind.TextFile }, loaded.Select(a => a.Kind));
        Assert.Equal(new int?[] { 11, 22 }, loaded.Select(a => a.ExplicitTokenCount));
        Assert.Equal(first, loaded[0].Data.ToArray());
        Assert.Equal(second, loaded[1].Data.ToArray());
        Assert.Equal(first.Length, loaded[0].ByteLength);
        Assert.Equal(second.Length, loaded[1].ByteLength);
    }

    [Fact]
    public async Task NullOrEmptyAttachmentList_ReturnsEmpty()
    {
        Assert.Empty(await _service.LoadTaskAttachmentsAsync(TaskWith(null)));
        Assert.Empty(await _service.LoadTaskAttachmentsAsync(TaskWith(Array.Empty<TaskAttachmentRecord>())));
    }

    [Theory]
    [InlineData(null, "")]                              // empty hash
    [InlineData(null, "NOSUCHHASH")]                    // unknown hash
    [InlineData("this is !!! not base64 ***", null)]    // blob exists but is not base64
    public async Task UnusableBlob_YieldsEmptyData_AndOtherAttachmentStillLoads(string? blobContent, string? literalHash)
    {
        byte[] valid = { 4, 5, 6 };
        string hash = blobContent is null ? literalHash! : await _repo.SaveBlobAsync(blobContent);
        var task = TaskWith(new[]
        {
            new TaskAttachmentRecord("bad.bin", "application/octet-stream", AttachmentKind.BinaryDocument, 10, hash, 1),
            await SavedAttachment("ok.bin", "application/octet-stream", AttachmentKind.BinaryDocument, valid, 2)
        });

        var loaded = await _service.LoadTaskAttachmentsAsync(task);

        Assert.Equal(2, loaded.Count);
        Assert.Equal("bad.bin", loaded[0].FileName);
        Assert.Equal(0, loaded[0].ByteLength);
        Assert.Equal(valid, loaded[1].Data.ToArray());
    }

    [Fact]
    public async Task NullTask_ThrowsArgumentNullException()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() => _service.LoadTaskAttachmentsAsync(null!));
    }
}
