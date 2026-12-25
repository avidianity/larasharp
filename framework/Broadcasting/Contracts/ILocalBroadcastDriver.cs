namespace Larasharp.Framework.Broadcasting.Contracts;

/// <summary>Marks a driver that sends no data, so its events need neither encryption nor a master key.</summary>
internal interface ILocalBroadcastDriver : IBroadcastDriver;
