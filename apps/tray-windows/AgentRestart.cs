namespace Skillhold.Tray;

/// <summary>Decides when a background agent that stopped by itself is started again.</summary>
internal sealed class AgentRestart {
	private static readonly TimeSpan FirstPause = TimeSpan.FromSeconds(30);
	private static readonly TimeSpan LongestPause = TimeSpan.FromMinutes(15);
	private static readonly TimeSpan StableAfter = TimeSpan.FromMinutes(5);
	private TimeSpan _pause = FirstPause;
	private DateTimeOffset _startedAt = DateTimeOffset.MinValue;
	private bool _isExpected;

	public void Started(DateTimeOffset now) {
		_isExpected = true;
		_startedAt = now;
	}

	/// <summary>Returns true when the caller should start the agent now, and counts that as a start.</summary>
	public bool TryBegin(AgentStatusSnapshot snapshot, TrayUpdate? update) {
		var now = snapshot.CheckedAt;
		if (snapshot.IsRunning) {
			_isExpected = true;
			if (now - _startedAt >= StableAfter) _pause = FirstPause;
			return false;
		}

		// A failed check does not prove that the agent stopped, and a rejected enrollment stops it for good.
		if (snapshot.State is not ("stopped" or "offline")) return false;
		// The updater stops the agent and starts it again. If the updater itself died, the agent resumes the update.
		if (update?.IsProgressing(now) == true) return false;
		if (!_isExpected && update?.IsUnfinished != true || now - _startedAt < _pause) return false;
		if (_startedAt != DateTimeOffset.MinValue) _pause = _pause * 2 < LongestPause ? _pause * 2 : LongestPause;
		Started(now);
		return true;
	}
}