using Skillhold.Notifications;

namespace Skillhold.Tray;

internal static class TrayNotificationText {
	public static string BuildBody(NotificationItem item) {
		var instruction = item.Kind switch {
			NotificationKind.Conflict => "Review the conflict in the web dashboard.",
			NotificationKind.Failure => "Check sync status in the web dashboard.",
			_ => "See what changed in the web dashboard.",
		};

		if (item.Count != 1 || item.Sources.Count != 1) {
			return instruction;
		}

		var source = item.Sources[0];
		var skillName = string.IsNullOrWhiteSpace(source.SkillName) ? null : source.SkillName;
		var deviceName = string.IsNullOrWhiteSpace(source.SourceDeviceName) ? null : source.SourceDeviceName;
		var context = (skillName, deviceName) switch {
			(not null, not null) => $"{skillName} · {deviceName}",
			_ => skillName ?? deviceName,
		};
		return context is null ? instruction : $"{context}{Environment.NewLine}{instruction}";
	}
}