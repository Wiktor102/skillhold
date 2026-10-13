namespace Skillhold.Runtime.Tests;

[AttributeUsage(AttributeTargets.Method)]
internal sealed class UnixFactAttribute : FactAttribute {
	public UnixFactAttribute() {
		if (OperatingSystem.IsWindows()) {
			Skip = "This test requires Unix filesystem or process behavior.";
		}
	}
}