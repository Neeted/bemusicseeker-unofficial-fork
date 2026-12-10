using System.ComponentModel;
using BeMusicSeeker.Views;
using SharpGen.Runtime;
using Vortice.Direct3D;
using D2D = Vortice.Direct2D1;
using Dxgi = Vortice.DXGI;
using FailureAction = BeMusicSeeker.Views.PlaybackViewerPresenter.DeviceRecovery.FailureAction;

namespace BeMusicSeeker.Tests;

/// <summary>実際の提示ループが使う候補選択と終端を、GPUの強制リセットに頼らず検証します。</summary>
[TestClass]
public sealed class PlaybackViewerDeviceRecoveryTests
{
    /// <summary>ハードウェアの再生成で画面提示が成功した場合は、次の消失でもハードウェアから再生成します。</summary>
    [TestMethod]
    public void SuccessfulHardwarePresentationKeepsHardwareForTheNextLoss()
    {
        var recovery = new PlaybackViewerPresenter.DeviceRecovery();
        Exception loss = NativeError(Dxgi.ResultCode.DeviceRemoved);
        Assert.AreEqual(DriverType.Hardware, recovery.Driver);
        recovery.ObservePresent(true);

        Assert.AreEqual(FailureAction.RetryAfterLoss, recovery.ObserveFailure(loss, hasDevice: true));
        Assert.AreEqual(DriverType.Hardware, recovery.Driver);
        recovery.ObservePresent(true);

        Assert.AreEqual(FailureAction.RetryAfterLoss, recovery.ObserveFailure(loss, hasDevice: true));
        Assert.AreEqual(DriverType.Hardware, recovery.Driver);
    }

    /// <summary>再生成したハードウェアで提示できず再び消失した場合はWARPへ進み、提示成功なら終端しません。</summary>
    [TestMethod]
    public void RepeatedHardwareLossBeforePresentCanRecoverOnWarp()
    {
        var recovery = new PlaybackViewerPresenter.DeviceRecovery();
        Assert.AreEqual(DriverType.Hardware, recovery.Driver);
        Assert.AreEqual(FailureAction.RetryAfterLoss,
            recovery.ObserveFailure(NativeError(Dxgi.ResultCode.DeviceRemoved), hasDevice: true));
        Assert.AreEqual(DriverType.Hardware, recovery.Driver);

        // 再生成できても、遮蔽の応答はフレーム提示の成功を表しません。
        recovery.ObservePresent(false);
        Assert.AreEqual(FailureAction.RetryAfterLoss,
            recovery.ObserveFailure(NativeError(D2D.ResultCode.RecreateTarget), hasDevice: true));
        Assert.AreEqual(DriverType.Warp, recovery.Driver);
        recovery.ObservePresent(true);

        Assert.AreEqual(FailureAction.RetryAfterLoss,
            recovery.ObserveFailure(NativeError(Dxgi.ResultCode.DeviceReset), hasDevice: true));
        Assert.AreEqual(DriverType.Warp, recovery.Driver);
        recovery.ObservePresent(true);
        Assert.AreEqual(FailureAction.RetryAfterLoss,
            recovery.ObserveFailure(NativeError(Dxgi.ResultCode.DeviceReset), hasDevice: true));
        Assert.AreEqual(DriverType.Warp, recovery.Driver);
    }

    /// <summary>生成不能でWARPに替えた後はWARPを実際の候補とし、再提示できなければ一度だけ終端を返します。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void HardwareInitializationFallbackUsesActualWarpDriver(bool hardwareIsRecreating)
    {
        var recovery = new PlaybackViewerPresenter.DeviceRecovery();
        Exception loss = NativeError(Dxgi.ResultCode.DeviceRemoved);
        if (hardwareIsRecreating)
        {
            Assert.AreEqual(FailureAction.RetryAfterLoss, recovery.ObserveFailure(loss, hasDevice: true));
        }
        Assert.AreEqual(DriverType.Hardware, recovery.Driver);
        Assert.AreEqual(FailureAction.TryWarpInitialization,
            recovery.ObserveFailure(NativeError(Dxgi.ResultCode.Unsupported), hasDevice: false));
        Assert.AreEqual(DriverType.Warp, recovery.Driver);

        Assert.AreEqual(FailureAction.RetryAfterLoss, recovery.ObserveFailure(loss, hasDevice: true));
        Assert.AreEqual(DriverType.Warp, recovery.Driver);
        recovery.ObservePresent(false);
        Assert.AreEqual(FailureAction.NotifyFailure, recovery.ObserveFailure(loss, hasDevice: true));
        Assert.AreEqual(FailureAction.None, recovery.ObserveFailure(loss, hasDevice: true));

        recovery.Reset();
        Assert.AreEqual(DriverType.Hardware, recovery.Driver);
        Assert.AreEqual(FailureAction.RetryAfterLoss, recovery.ObserveFailure(loss, hasDevice: true));
    }

    /// <summary>WARPの生成自体が失敗したときは、生成済みのデバイスの消失として再試行しません。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void WarpInitializationFailureEndsOnce(bool warpIsRecreating)
    {
        var recovery = new PlaybackViewerPresenter.DeviceRecovery();
        Exception loss = NativeError(Dxgi.ResultCode.DeviceRemoved);
        Assert.AreEqual(FailureAction.RetryAfterLoss, recovery.ObserveFailure(loss, hasDevice: true));
        Assert.AreEqual(FailureAction.RetryAfterLoss, recovery.ObserveFailure(loss, hasDevice: true));
        if (warpIsRecreating)
        {
            Assert.AreEqual(FailureAction.RetryAfterLoss, recovery.ObserveFailure(loss, hasDevice: true));
        }
        Assert.AreEqual(DriverType.Warp, recovery.Driver);

        Assert.AreEqual(FailureAction.NotifyFailure, recovery.ObserveFailure(loss, hasDevice: false));
        Assert.AreEqual(FailureAction.None, recovery.ObserveFailure(loss, hasDevice: false));
    }

    /// <summary>通常の描画、データ、ウィンドウ操作の失敗はデバイス消失として再試行しません。</summary>
    [TestMethod]
    public void OrdinaryErrorsEndInsteadOfSwitchingDrivers()
    {
        var recovery = new PlaybackViewerPresenter.DeviceRecovery();
        Assert.AreEqual(FailureAction.NotifyFailure,
            recovery.ObserveFailure(new Win32Exception(1400), hasDevice: false));

        recovery.Reset();
        Assert.AreEqual(FailureAction.NotifyFailure,
            recovery.ObserveFailure(new InvalidOperationException(), hasDevice: true));

        recovery.Reset();
        Assert.AreEqual(FailureAction.RetryAfterLoss,
            recovery.ObserveFailure(NativeError(Dxgi.ResultCode.DeviceRemoved), hasDevice: true));
        Assert.AreEqual(FailureAction.NotifyFailure,
            recovery.ObserveFailure(NativeError(Dxgi.ResultCode.InvalidCall), hasDevice: true));
    }

    private static SharpGenException NativeError(Result result) => Assert.ThrowsExactly<SharpGenException>(() => result.CheckError());
}
