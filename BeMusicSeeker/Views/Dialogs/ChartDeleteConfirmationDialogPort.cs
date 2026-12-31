using System.Threading.Tasks;
using BeMusicSeeker.Models;
using BeMusicSeeker.ViewModels;

namespace BeMusicSeeker.Views.Dialogs;

/// <summary>譜面の削除の確認を、共通のダイアログ窓口で表示します。</summary>
internal sealed class ChartDeleteConfirmationDialogPort : IChartDeleteConfirmationDialogPort
{
    private readonly IUiDialogService dialogs;

    internal ChartDeleteConfirmationDialogPort(IUiDialogService dialogs)
    {
        this.dialogs = dialogs;
    }

    /// <inheritdoc />
    public async Task<UiInteractionResult<bool>> ShowAsync(ChartDeleteConfirmationRequest request)
    {
        UiWindowDialogResult<bool> result = await dialogs.ShowWindowAsync(
            new UiWindowDialogRequest<ChartDeleteConfirmDialog, bool>(
                () => new ChartDeleteConfirmDialog(request),
                dialog => dialog.DeletesWholeFolders));
        return UiDialogInteractionAdapter.FromWindowResult(result);
    }
}
