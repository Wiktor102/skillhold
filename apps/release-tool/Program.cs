using System.Security.Cryptography;
using System.Text.Json;
using Skillhold.ReleaseTrust;

try {
	if (args.Length is 2 or 3 && args[0] == "windows-version") {
		Console.WriteLine(WindowsPackageVersion.ToNumeric(args[1], args.Length == 3 ? int.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture) : null));
		return 0;
	}
	if (args.Length == 5 && args[0] == "apphost") {
		Microsoft.NET.HostModel.AppHost.HostWriter.CreateAppHost(args[1], args[2], args[3],
			windowsGraphicalUserInterface: args[2].EndsWith(".exe", StringComparison.OrdinalIgnoreCase),
			assemblyToCopyResourcesFrom: args[4] == "-" ? null : args[4]);
		return 0;
	}
	if (args.Length == 4 && args[0] == "sign") {
		var bytes = await File.ReadAllBytesAsync(args[1]);
		if (bytes.Length > ReleaseVerifier.MaximumManifestBytes) throw new InvalidDataException("Manifest is too large.");
		var manifest = JsonSerializer.Deserialize<Skillhold.Contracts.ReleaseManifest>(bytes, ReleaseVerifier.JsonOptions)
			?? throw new InvalidDataException("Manifest is missing.");
		ReleaseVerifier.Validate(manifest, allowDevelopment: true);
		using var rsa = RSA.Create();
		rsa.ImportFromPem(await File.ReadAllTextAsync(args[2]));
		if (rsa.KeySize < 3072) throw new InvalidDataException("Release keys must be at least RSA 3072 bits.");
		var signature = rsa.SignData(bytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
		// Verify the exact serialized bytes and duplicate-property rules before publishing a signature.
		_ = ReleaseVerifier.Verify(bytes, Convert.ToBase64String(signature), rsa.ExportSubjectPublicKeyInfoPem(), true);
		await File.WriteAllTextAsync(args[3], Convert.ToBase64String(signature) + "\n");
		return 0;
	}
	if (args.Length == 3 && args[0] == "verify-development") {
		var package = await DevelopmentPackageVerifier.VerifyAsync(args[1], args[2]);
		Console.WriteLine(JsonSerializer.Serialize(package, ReleaseVerifier.JsonOptions));
		return 0;
	}
	if (args.Length is 4 or 5 && args[0] == "verify") {
		var bytes = await File.ReadAllBytesAsync(args[1]);
		var signature = await File.ReadAllTextAsync(args[2]);
		var key = await File.ReadAllTextAsync(args[3]);
		_ = ReleaseVerifier.Verify(bytes, signature, key, args.Length == 5 && args[4] == "--development");
		Console.WriteLine("Release manifest verified.");
		return 0;
	}
	Console.Error.WriteLine("Usage: release-tool sign <manifest> <private-key-file> <signature-output> | verify <manifest> <signature> <pinned-public-key> [--development] | verify-development <directory> <pinned-public-key> | apphost <template> <output> <relative-assembly> <resource-assembly-or-dash>");
	return 2;
} catch (Exception exception) when (exception is IOException or InvalidDataException or CryptographicException or JsonException or ArgumentException or FormatException or OverflowException) {
	Console.Error.WriteLine("Release validation or signing failed. Check the manifest and key files.");
	return 3;
}