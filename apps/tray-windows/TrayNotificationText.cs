using Skillhold.Notifications;

namespace Skillhold.Tray;

internal static class TrayNotificationText {
	public static string BuildBody(NotificationItem item) {
		var instruction = item.Kind switch {
			NotificationKind.Conflict => "Review the conflict in the web dashboard.",
			NotificationKind.Failure => "Check sync status in the web dashboard.",
			_ => "See what changed in the web dashboard.",
		};

		if (item.Count != 1 || item.Sources is not [var source]) {
			return instruction;
		}

		var context = (source.SkillName, source.SourceDeviceName) switch {
			(string skillName, string deviceName) => $"{skillName} · {deviceName}",
			_ => source.SkillName ?? source.SourceDeviceName,
		};
		return context is null ? instruction : $"{context}{Environment.NewLine}{instruction}";
	}
}