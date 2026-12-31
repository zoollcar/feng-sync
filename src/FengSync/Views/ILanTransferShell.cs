namespace FengSync.Views;

/// <summary>
/// The lifecycle hook a desktop shell supplies to <see cref="LanTransferWindow"/>. The window reports its
/// open and closed state here so a host can await listener teardown before shutting the process down.
/// </summary>
public interface ILanTransferShell
{
    /// <summary>Called when the LAN transfer window has opened and now owns the fixed listen port.</summary>
    void LatchLanTransfer(LanTransferWindow window);

    /// <summary>Called once the LAN transfer window has closed and stopped its listener.</summary>
    void ReleaseLanTransfer(LanTransferWindow window);
}
