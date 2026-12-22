namespace Larasharp.Framework.Configuration;

/// <summary>Result of encrypting an environment file.</summary>
public sealed record EnvEncryptionResult(string SourcePath, string TargetPath, string Key, bool KeyGenerated);
