using System.Text.Json.Serialization;

namespace Skillhold.Contracts.Transport;

public sealed record ProtocolRange(int Minimum, int Maximum, int Preferred) {
	public bool Supports(int version) => version >= Minimum && version <= Maximum;
}

public sealed record BootstrapResponse(
	string ServerVersion,
	ProtocolRange Protocol,
	IReadOnlyList<string> Capabilities,
	bool IsDevelopment = false,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? PublicUrl = null);