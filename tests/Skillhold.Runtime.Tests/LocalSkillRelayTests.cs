using Skillhold.Contracts.Transport;
using Skillhold.Server.Devices;
using Skillhold.Server.Library;

namespace Skillhold.Runtime.Tests;

public sealed class LocalSkillRelayTests {
	private static readonly TimeSpan Long = TimeSpan.FromSeconds(20);
	private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);
	private static readonly Guid Device = Guid.NewGuid();

	[Fact]
	public async Task HeldRequestIsAnsweredWhenACommandArrives() {
		var relay = new LocalSkillRelay(TimeProvider.System, null);
		var held = relay.PollAsync(Device, Long, CancellationToken.None);
		Assert.False(held.IsCompleted);

		var request = Read();
		var owner = relay.RequestAsync(Device, request, CancellationToken.None);
		Assert.True((await held.WaitAsync(Limit)).Waiting);
		var command = Assert.Single(relay.Poll(Device).Commands);
		Assert.Equal(request, command.Request);
		var response = new LocalSkillCommandResponse("ok", request.SkillId, Guid.NewGuid(), "Synthetic", []);
		Assert.True(await relay.CompleteAsync(Device, command.RequestId, response));
		Assert.Equal(response, await owner.WaitAsync(Limit));
	}

	[Fact]
	public async Task CommandThatIsAlreadyWaitingIsAnsweredAtOnce() {
		var relay = new LocalSkillRelay(TimeProvider.System, null);
		relay.Poll(Device);
		using var stopped = new CancellationTokenSource();
		var owner = relay.RequestAsync(Device, Read(), stopped.Token);
		Assert.True((await relay.PollAsync(Device, Long, CancellationToken.None).WaitAsync(Limit)).Waiting);
		await stopped.CancelAsync();
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => owner);
		// Nothing is left to run once the owner has given up.
		Assert.Empty(relay.Poll(Device).Commands);
	}

	[Fact]
	public async Task HeldRequestEndsEmptyAfterItsWait() {
		var relay = new LocalSkillRelay(TimeProvider.System, null);
		Assert.Empty((await relay.PollAsync(Device, TimeSpan.FromMilliseconds(50), CancellationToken.None).WaitAsync(Limit)).Commands);
		Assert.Empty((await relay.PollAsync(Device, TimeSpan.FromSeconds(-5), CancellationToken.None).WaitAsync(Limit)).Commands);
	}

	[Fact]
	public async Task NewerRequestTakesOverFromTheOneBefore() {
		var relay = new LocalSkillRelay(TimeProvider.System, null);
		var abandoned = relay.PollAsync(Device, Long, CancellationToken.None);
		var current = relay.PollAsync(Device, Long, CancellationToken.None);
		Assert.Empty((await abandoned.WaitAsync(Limit)).Commands);

		using var stopped = new CancellationTokenSource();
		var owner = relay.RequestAsync(Device, Read(), stopped.Token);
		Assert.True((await current.WaitAsync(Limit)).Waiting);
		await stopped.CancelAsync();
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => owner);
	}

	[Fact]
	public async Task DeviceIsOnlineWhileItsRequestIsHeldAndOfflineSomeTimeAfterItEnds() {
		var clock = new AdjustableClock();
		var relay = new LocalSkillRelay(clock, null);
		using var disconnected = new CancellationTokenSource();
		var held = relay.PollAsync(Device, Long, disconnected.Token);
		clock.Advance(TimeSpan.FromSeconds(15));
		using var stopped = new CancellationTokenSource();
		var owner = relay.RequestAsync(Device, Read(), stopped.Token);
		Assert.True((await held.WaitAsync(Limit)).Waiting);
		await stopped.CancelAsync();
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => owner);

		held = relay.PollAsync(Device, Long, disconnected.Token);
		await disconnected.CancelAsync();
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => held);
		clock.Advance(TimeSpan.FromSeconds(11));
		var offline = await Assert.ThrowsAsync<LibraryException>(() => relay.RequestAsync(Device, Read(), CancellationToken.None));
		Assert.Equal("device_offline", offline.Code);
	}

	private static LocalSkillCommandRequest Read() => new(Guid.NewGuid(), "read", Guid.NewGuid(), null, null, null);

	private sealed class AdjustableClock : TimeProvider {
		private DateTimeOffset now = DateTimeOffset.UtcNow;
		public override DateTimeOffset GetUtcNow() => now;
		public void Advance(TimeSpan duration) => now += duration;
	}
}