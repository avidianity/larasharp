namespace Larasharp.Framework.Broadcasting.Contracts;

/// <summary>Marks a driver that sends no data, so its events need no master key.</summary>
/// <remarks>The mark gives no access to the plain payload: <see cref="BroadcastMessage.Deliveries"/> of encrypted channels stay encrypted.</remarks>
public interface ILocalBroadcastDriver : IBroadcastDriver;
