using System.Reflection;
using Skillhold.Agent;

namespace Skillhold.Runtime.Tests;

public sealed class AgentJsonTests {
	[Fact]
	public void EveryMessageExchangedWithTheServerHasAGeneratedSerializer() {
		var messages = typeof(BackgroundServiceApiClient)
			.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
			.SelectMany(method => method.GetParameters().Select(parameter => parameter.ParameterType)
				.Concat(method.ReturnType.IsGenericType ? method.ReturnType.GetGenericArguments() : []))
			.Where(type => type.Namespace == "Skillhold.Contracts.Transport")
			.Append(typeof(ClaimUpdateRequest))
			.Distinct()
			.ToArray();
		Assert.True(messages.Length > 15);
		// Asking for a type without one throws, because the background service has no reflection fallback.
		Assert.All(messages, type => Assert.Equal(type, AgentJson.Web.GetTypeInfo(type).Type));
	}
}