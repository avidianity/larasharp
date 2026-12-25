namespace Larasharp.Framework.Configuration;

/// <summary>Checks the settings of one package at startup.</summary>
internal sealed record SettingsCheck(Type Settings, Action<IServiceProvider> Run);
