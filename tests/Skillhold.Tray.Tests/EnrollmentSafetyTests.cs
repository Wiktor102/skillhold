namespace Skillhold.Tray.Tests;

public sealed class EnrollmentSafetyTests {
	[Theory]
	[InlineData("http://fixture.invalid", false)]
	[InlineData("https://user:secret@fixture.invalid", false)]
	[InlineData("https://fixture.invalid?token=synthetic", true)]
	[InlineData("https://fixture.invalid/#fragment", true)]
	[InlineData("file:///fixture", true)]
	[InlineData("https://fixture.invalid/base", false)]
	[InlineData("http://fixture.invalid/api/", true)]
	public void ServerEntryRejectsInsecureOrCredentialBearingAddresses(string address, bool development) =>
		Assert.Throws<InvalidDataException>(() => TrayEnrollmentSafety.ValidateServer(address, development));

	[Fact]
	public void DevelopmentHttpRequiresExplicitSelection() {
		Assert.Equal("http", TrayEnrollmentSafety.ValidateServer("http://fixture.invalid", true).Scheme);
		Assert.Equal("https", TrayEnrollmentSafety.ValidateServer("https://fixture.invalid", false).Scheme);
	}
}