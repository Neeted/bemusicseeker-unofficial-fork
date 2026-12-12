using System.Collections.Generic;
using BeMusicSeeker.Models.LR2;

namespace BeMusicSeeker.Models.BmsLibraryInternal;

internal sealed class IrDataLoadResult
{
    public List<LR2SongDBExtended.ir_data> Rows { get; } = [];

    public long DbReadMs { get; set; }

    public bool ReadOnly { get; set; }

    public long DbLockWaitMs { get; set; }
}
