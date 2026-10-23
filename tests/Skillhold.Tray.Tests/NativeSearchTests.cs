using System.ComponentModel;

namespace Skillhold.Tray.Tests;

public sealed class NativeSearchTests {
	[Fact]
	public void RegistersPayloadAndPreloadsItsResourceLibraryAfterRestrictingSearch() {
		var payload = Path.GetFullPath(Path.Combine("synthetic-package", "tray"));
		var calls = new List<string>();
		var handles = TrayNativeSearch.Configure(payload, flags => {
			Assert.Equal(0x1000u, flags);
			calls.Add("defaults");
			return true;
		}, directory => {
			Assert.Equal(payload, directory);
			calls.Add("payload");
			return 123;
		}, (library, file, flags) => {
			Assert.Equal(Path.Combine(payload, "Microsoft.Windows.ApplicationModel.Resources.dll"), library);
			Assert.True(Path.IsPathFullyQualified(library));
			Assert.Equal(0, file);
			Assert.Equal(0x1100u, flags);
			calls.Add("resource");
			return 456;
		}, () => throw new InvalidOperationException("Successful calls must not read a stale error."));
		Assert.Equal(["defaults", "payload", "resource"], calls);
		Assert.Equal((123, 456), ((int)handles.DirectoryCookie, (int)handles.ResourceModule));
	}

	[Fact]
	public void DefaultSearchFailureStopsBeforeAddingDirectoryOrLoading() {
		var error = Assert.Throws<Win32Exception>(() => TrayNativeSearch.Configure(Path.GetTempPath(),
			_ => false, _ => throw new InvalidOperationException("Must stop after failure."),
			(_, _, _) => throw new InvalidOperationException("Must stop after failure."), () => 87));
		Assert.Equal(87, error.NativeErrorCode);
	}

	[Fact]
	public void RegistrationFailurePreservesNativeErrorAndStopsBeforeLoading() {
		var error = Assert.Throws<Win32Exception>(() => TrayNativeSearch.Configure(Path.GetTempPath(),
			_ => true, _ => 0,
			(_, _, _) => throw new InvalidOperationException("Must stop after failure."), () => 5));
		Assert.Equal(5, error.NativeErrorCode);
	}

	[Fact]
	public void ResourceLoadFailurePreservesNativeError() {
		var error = Assert.Throws<Win32Exception>(() => TrayNativeSearch.Configure(Path.GetTempPath(),
			_ => true, _ => 123, (_, _, _) => 0, () => 126));
		Assert.Equal(126, error.NativeErrorCode);
	}

	[Theory]
	[InlineData("synthetic-relative")]
	[InlineData("")]
	[InlineData("../tray")]
	public void RelativePathIsRejectedBeforeChangingProcessSearch(string payload) {
		Assert.Throws<ArgumentException>(() => TrayNativeSearch.Configure(payload,
			_ => throw new InvalidOperationException("Must validate first."),
			_ => throw new InvalidOperationException("Must validate first."),
			(_, _, _) => throw new InvalidOperationException("Must validate first."), () => 0));
	}

	[Theory]
	[InlineData("--help")]
	[InlineData("-h")]
	public void HelpDoesNotConfigureNativeSearch(string option) {
		var help = false;
		TrayLaunchMode.Run([option], () => help = true, () => TrayNativeSearch.Configure(Path.GetTempPath(),
			_ => throw new InvalidOperationException("Help must not change native search."),
			_ => 0, (_, _, _) => 0, () => 0));
		Assert.True(help);
	}
}