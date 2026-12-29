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
		Assert.All(messages, type => Assert.NotNull(AgentJson.Default.GetTypeInfo(type)));
	}
}