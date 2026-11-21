namespace Skillhold.Tray.Tests;

public sealed class IconIdentityTests {
	[Fact]
	public void PackageUpgradeChangesIconGuidWithoutChangingResidentOwner() {
		var versionA = Path.GetFullPath("SyntheticPackages/Skillhold_1.0.0/Skillhold.Tray.exe");
		var versionB = Path.GetFullPath("SyntheticPackages/Skillhold_1.1.0/Skillhold.Tray.exe");
		var ownerA = TrayIconIdentity.OwnerKey("synthetic-user-a", "Synthetic.Skillhold_family", versionA);
		var ownerB = TrayIconIdentity.OwnerKey("synthetic-user-a", "Synthetic.Skillhold_family", versionB);
		Assert.Equal(ownerA, ownerB);
		Assert.NotEqual(TrayIconIdentity.Create(ownerA, versionA), TrayIconIdentity.Create(ownerB, versionB));
		Assert.Equal(TrayIconIdentity.Create(ownerA, versionA), TrayIconIdentity.Create(ownerA, versionA.ToUpperInvariant()));
		Assert.Equal(TrayIconIdentity.Create(ownerA, versionB), TrayIconIdentity.Create(ownerB, versionB));
		var otherUser = TrayIconIdentity.OwnerKey("synthetic-user-b", "Synthetic.Skillhold_family", versionB);
		Assert.NotEqual(ownerB, otherUser);
		Assert.NotEqual(TrayIconIdentity.Create(ownerB, versionB), TrayIconIdentity.Create(otherUser, versionB));
	}

	[Fact]
	public void OwnerKeyKeepsExistingHashContract() {
		var expected = "Skillhold.Tray." + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("synthetic-user|Synthetic.Skillhold_family")));
		Assert.Equal(expected, TrayIconIdentity.OwnerKey("synthetic-user", "Synthetic.Skillhold_family", Path.GetFullPath("unused.exe")));
	}
}