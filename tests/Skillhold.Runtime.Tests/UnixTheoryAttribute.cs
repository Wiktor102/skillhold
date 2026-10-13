namespace Skillhold.Runtime.Tests;

[AttributeUsage(AttributeTargets.Method)]
internal sealed class UnixTheoryAttribute : TheoryAttribute {
	public UnixTheoryAttribute() {
		if (OperatingSystem.IsWindows()) {
			Skip = "This test requires Unix filesystem or process behavior.";
		}
	}
}