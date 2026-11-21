using Skillhold.Notifications;
using Skillhold.Tray;

namespace Skillhold.Tray.Tests;

public sealed class NotificationTextTests {
	[Theory]
	[InlineData(NotificationKind.SharedChange, "See what changed in the web dashboard.")]
	[InlineData(NotificationKind.Conflict, "Review the conflict in the web dashboard.")]
	[InlineData(NotificationKind.Failure, "Check sync status in the web dashboard.")]
	public void OlderJournalDetailsWithOnlyIdsProduceAnAction(NotificationKind kind, string expected) {
		var id = Guid.NewGuid();
		var item = new NotificationItem(kind, "Fixture", $"Changed: {id}. Source: {id}. Revision: {id}.",
			1, 1, 1, [new(id, null, id, null, id, null)], false, false);

		Assert.Equal(expected, TrayNotificationText.BuildBody(item));
	}

	[Fact]
	public void SingleChangeShowsKnownNamesButGroupedChangesUseSummary() {
		var item = new NotificationItem(NotificationKind.SharedChange, "Fixture", "Fixture detail",
			1, 1, 1, [new(Guid.NewGuid(), "Laptop", Guid.NewGuid(), "markdown-tools", Guid.NewGuid(), null)],
			false, false);

		Assert.Equal($"markdown-tools · Laptop{Environment.NewLine}See what changed in the web dashboard.",
			TrayNotificationText.BuildBody(item));
		Assert.Equal("See what changed in the web dashboard.",
			TrayNotificationText.BuildBody(item with { Count = 2, IsCatchUp = true }));
	}
}