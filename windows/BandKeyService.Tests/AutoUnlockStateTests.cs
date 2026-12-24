using BandKeyService;
using Xunit;

namespace BandKeyService.Tests;

public sealed class AutoUnlockStateTests
{
    [Fact]
    public void NotReadyReturnsZero()
    {
        var state = new AutoUnlockState(() => false);

        Assert.Equal(0, state.RequestAutoUnlock());
        Assert.False(state.UnlockReady);
        Assert.Null(state.PendingAutoUnlockRequestId);
    }

    [Fact]
    public void ReadyReturnsIncrementingRequestIds()
    {
        var state = new AutoUnlockState(() => true);

        Assert.Equal(1, state.RequestAutoUnlock());
        Assert.Equal(2, state.RequestAutoUnlock());
        Assert.Equal(2, state.PendingAutoUnlockRequestId);
        Assert.True(state.HasPendingAutoUnlock);
    }

    [Fact]
    public void AcknowledgeClearsPending()
    {
        var state = new AutoUnlockState(() => true);
        var requestId = state.RequestAutoUnlock();

        Assert.Equal(1, requestId);
        Assert.True(state.TryAcknowledge(requestId));
        Assert.Null(state.PendingAutoUnlockRequestId);
        Assert.False(state.HasPendingAutoUnlock);
        Assert.False(state.TryAcknowledge(requestId));
        Assert.False(state.TryAcknowledge(0));
    }

    [Fact]
    public void CancelInvalidatesPending()
    {
        var state = new AutoUnlockState(() => true);
        var requestId = state.RequestAutoUnlock();

        Assert.Equal(1, requestId);
        Assert.True(state.CancelPendingAutoUnlock());
        Assert.Null(state.PendingAutoUnlockRequestId);
        Assert.False(state.HasPendingAutoUnlock);
        Assert.False(state.TryAcknowledge(requestId));
        Assert.False(state.CancelPendingAutoUnlock());
    }

    [Fact]
    public void PasswordFailureBlocksReadyUntilCleared()
    {
        // baseReady 表示“已配对设备存在且凭据可用”；凭据被系统拒绝后随之变为不可用。
        var credentialUsable = true;
        var state = new AutoUnlockState(() => credentialUsable);

        Assert.Equal(1, state.RequestAutoUnlock());
        Assert.True(state.UnlockReady);

        state.MarkPasswordFailed();
        credentialUsable = false;

        Assert.True(state.CredentialRejected);
        Assert.False(state.UnlockReady);
        Assert.Null(state.PendingAutoUnlockRequestId);
        Assert.Equal(0, state.RequestAutoUnlock());
        Assert.False(state.TryAcknowledge(1));

        credentialUsable = true;
        state.ClearPasswordFailure();

        Assert.False(state.CredentialRejected);
        Assert.True(state.UnlockReady);
        Assert.True(state.RequestAutoUnlock() > 0);
    }
}
