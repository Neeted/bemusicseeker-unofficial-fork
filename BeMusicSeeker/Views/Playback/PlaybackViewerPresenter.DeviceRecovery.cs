#nullable enable
using System;
using SharpGen.Runtime;
using Vortice.Direct3D;

namespace BeMusicSeeker.Views;

internal sealed partial class PlaybackViewerPresenter
{
    /// <summary>大型再生面のデバイス候補と、一回の消失から回復を試みる順序を保持します。</summary>
    internal sealed class DeviceRecovery
    {
        private Stage stage;

        /// <summary>現在の候補そのものを使用して、次のデバイスを生成します。</summary>
        internal DriverType Driver => stage switch
        {
            Stage.Hardware or Stage.RecreatingHardware => DriverType.Hardware,
            Stage.Warp or Stage.RecreatingWarp => DriverType.Warp,
            _ => throw new InvalidOperationException("表示要求はすでに終端しています。"),
        };

        /// <summary>表示を取り下げた後や終端した要求の次は、ハードウェアから試します。</summary>
        internal void Reset() => stage = Stage.Hardware;

        /// <summary>実際に提示できた時点で、現在のドライバーでの再生成を次の消失に備えます。</summary>
        internal void ObservePresent(bool presented)
        {
            if (presented)
            {
                stage = stage switch
                {
                    Stage.RecreatingHardware => Stage.Hardware,
                    Stage.RecreatingWarp => Stage.Warp,
                    _ => stage,
                };
            }
        }

        /// <summary>生成そのものの失敗と、確保したデバイスでの消失を区別して次の処理を選びます。</summary>
        internal FailureAction ObserveFailure(Exception error, bool hasDevice)
        {
            if (stage == Stage.Failed)
            {
                return FailureAction.None;
            }
            if (!hasDevice && Driver == DriverType.Hardware && error is SharpGenException)
            {
                stage = Stage.Warp;
                return FailureAction.TryWarpInitialization;
            }
            if (hasDevice && IsDeviceLoss(error))
            {
                switch (stage)
                {
                    case Stage.Hardware:
                        stage = Stage.RecreatingHardware;
                        return FailureAction.RetryAfterLoss;
                    case Stage.RecreatingHardware:
                        stage = Stage.Warp;
                        return FailureAction.RetryAfterLoss;
                    case Stage.Warp:
                        stage = Stage.RecreatingWarp;
                        return FailureAction.RetryAfterLoss;
                }
            }

            stage = Stage.Failed;
            return FailureAction.NotifyFailure;
        }

        /// <summary>回復の継続、または現在の表示要求の終端に必要な処理です。</summary>
        internal enum FailureAction
        {
            /// <summary>この表示要求の終端をすでに決定しています。</summary>
            None,
            /// <summary>生成候補をWARPに替え、描画待ちの取得要求を引き継ぎます。</summary>
            TryWarpInitialization,
            /// <summary>消失した描画先の取得要求を終え、新しい候補で現在のシーンを描きます。</summary>
            RetryAfterLoss,
            /// <summary>現在の表示要求を一度だけ終端します。</summary>
            NotifyFailure,
        }

        private enum Stage
        {
            Hardware,
            RecreatingHardware,
            Warp,
            RecreatingWarp,
            Failed,
        }
    }
}
