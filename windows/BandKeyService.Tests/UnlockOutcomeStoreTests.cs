using BandKeyService;
using Xunit;

namespace BandKeyService.Tests;

public sealed class UnlockOutcomeStoreTests
{
    [Fact]
    public void AcceptedBoundToDeviceIsVisibleToOwner()
    {
        var store = new UnlockOutcomeStore();
        store.MarkAccepted(1, "dev-a");

        var snapshot = store.Snapshot(1, "dev-a");

        Assert.NotNull(snapshot);
        Assert.Equal(UnlockOutcomeStore.Accepted, snapshot.State);
        Assert.False(snapshot.Success);
        Assert.False(snapshot.Completed);
    }

    [Fact]
    public void OtherDeviceCannotReadStatus()
    {
        var store = new UnlockOutcomeStore();
        store.MarkAccepted(1, "dev-a");

        Assert.Null(store.Snapshot(1, "dev-b"));
        Assert.Null(store.Snapshot(1, null));
        Assert.Null(store.Snapshot(1, ""));
        Assert.Null(store.Snapshot(999, "dev-a"));
    }

    [Fact]
    public void UsbRecordWithoutDeviceIsNotQueryable()
    {
        var store = new UnlockOutcomeStore();
        store.MarkAccepted(2, null);

        Assert.Null(store.Snapshot(2, "dev-a"));
        Assert.Null(store.Snapshot(2, null));
    }

    [Fact]
    public void StatesAdvanceMonotonically()
    {
        var store = new UnlockOutcomeStore();
        store.MarkAccepted(3, "dev-a");

        var accepted = store.Snapshot(3, "dev-a");
        Assert.NotNull(accepted);
        Assert.Equal(UnlockOutcomeStore.Accepted, accepted.State);
        Assert.False(accepted.Completed);

        store.MarkSubmitted(3);
        var submitted = store.Snapshot(3, "dev-a");
        Assert.NotNull(submitted);
        Assert.Equal(UnlockOutcomeStore.Submitted, submitted.State);
        Assert.False(submitted.Completed);

        store.MarkCompleted(3, true, null);
        var succeeded = store.Snapshot(3, "dev-a");
        Assert.NotNull(succeeded);
        Assert.Equal(UnlockOutcomeStore.Succeeded, succeeded.State);
        Assert.True(succeeded.Success);
        Assert.True(succeeded.Completed);

        store.MarkSubmitted(3);
        var after = store.Snapshot(3, "dev-a");
        Assert.NotNull(after);
        Assert.Equal(UnlockOutcomeStore.Succeeded, after.State);
        Assert.True(after.Completed);
    }

    [Fact]
    public void SubmittedBeforeAcceptedKeepsDeviceBinding()
    {
        var store = new UnlockOutcomeStore();
        store.MarkSubmitted(10);
        store.MarkAccepted(10, "dev-a");

        var snapshot = store.Snapshot(10, "dev-a");

        Assert.NotNull(snapshot);
        Assert.Equal(UnlockOutcomeStore.Submitted, snapshot.State);
    }

    [Fact]
    public void FailOutstandingMarksPendingFailed()
    {
        var store = new UnlockOutcomeStore();
        store.MarkAccepted(4, "dev-a");

        var failed = store.FailOutstanding("delivery_failed");

        var snapshot = store.Snapshot(4, "dev-a");
        Assert.Equal(1, failed);
        Assert.NotNull(snapshot);
        Assert.Equal(UnlockOutcomeStore.Failed, snapshot.State);
        Assert.False(snapshot.Success);
        Assert.Equal("delivery_failed", snapshot.Error);
        Assert.True(snapshot.Completed);
    }

    [Fact]
    public void JournalFileRecoversFinalOutcomeAndIsConsumed()
    {
        var dir = Path.Combine(
            Path.GetTempPath(),
            "bandkey-outcome-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var store = new UnlockOutcomeStore(dir);
            store.MarkAccepted(77, "dev-a");
            var journalPath = Path.Combine(dir, "77.result");
            File.WriteAllText(journalPath, "success");

            var snapshot = store.Snapshot(77, "dev-a");

            Assert.NotNull(snapshot);
            Assert.Equal(UnlockOutcomeStore.Succeeded, snapshot.State);
            Assert.True(snapshot.Success);
            Assert.True(snapshot.Completed);
            Assert.Null(snapshot.Error);
            Assert.Null(store.Snapshot(77, "other-device"));
            Assert.False(File.Exists(journalPath));
        }
        finally
        {
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch
            {
                // 临时目录清理失败不影响测试结果
            }
        }
    }
}
