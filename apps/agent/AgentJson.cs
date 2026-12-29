using System.Text.Json;
using System.Text.Json.Serialization;
using Skillhold.Contracts.Events;
using Skillhold.Contracts.Transport;

namespace Skillhold.Agent;

/// <summary>
/// Everything the background service exchanges with the server. The serializers are generated when it is built:
/// creating them through reflection costs more time and memory at every start than the synchronization itself.
/// </summary>
[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(BackgroundServiceStatus))]
[JsonSerializable(typeof(BeginPairingRequest))]
[JsonSerializable(typeof(BeginPairingResponse))]
[JsonSerializable(typeof(BootstrapResponse))]
[JsonSerializable(typeof(ClaimPairingResponse))]
[JsonSerializable(typeof(ClaimUpdateRequest))]
[JsonSerializable(typeof(DeploymentInventoryRequest))]
[JsonSerializable(typeof(DeploymentObservationsRequest))]
[JsonSerializable(typeof(DeploymentStateResponse))]
[JsonSerializable(typeof(DeploymentSyncPrompt))]
[JsonSerializable(typeof(DeviceCreateSkillRequest))]
[JsonSerializable(typeof(DeviceLibraryAcknowledgementRequest))]
[JsonSerializable(typeof(DeviceLibrarySnapshotResponse))]
[JsonSerializable(typeof(DeviceSummaryResponse))]
[JsonSerializable(typeof(HeartbeatRequest))]
[JsonSerializable(typeof(HeartbeatResponse))]
[JsonSerializable(typeof(LibraryChangeListResponse))]
[JsonSerializable(typeof(LibraryMutationResponse))]
[JsonSerializable(typeof(LibrarySyncPrompt))]
[JsonSerializable(typeof(LocalSkillCommandListResponse))]
[JsonSerializable(typeof(LocalSkillCommandResponse))]
[JsonSerializable(typeof(PairingStatusResponse))]
[JsonSerializable(typeof(PublishSkillRevisionRequest))]
[JsonSerializable(typeof(ReportUpdateCheckpointRequest))]
[JsonSerializable(typeof(UpdateCommandResponse))]
[JsonSerializable(typeof(UpdateJobListResponse))]
[JsonSerializable(typeof(UpdateJobResponse))]
internal sealed partial class AgentJson : JsonSerializerContext {
	// Default may not exist yet here: it is initialized in the generated part of this class.
	public static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web) { TypeInfoResolver = new AgentJson() };
}

/// <summary>Claiming an update sends an empty object.</summary>
internal sealed record ClaimUpdateRequest;