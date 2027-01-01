using System;
using System.Linq;
using System.Windows;

namespace BeMusicSeeker.Models;

/// <summary>
/// 表示先ごとのメイン一覧の列設定（幅・表示位置・表示状態）を表します。
/// 設定として永続化される値で、Properties の設定と画面の両方が使うため、Models に置きます。
/// クラス名・プロパティ名（綴り誤りの <c>CharcterEncoding</c> を含む）・<see cref="ViewKind"/> と Visibility の列挙名は
/// user.config の XML の要素名・値になるため、引き続き表示できる列では保持します。
/// 廃止した列の要素は読込み時に無視され、再保存時には残る列の設定だけを出力します。
/// <c>XmlRoot</c>・<c>XmlType</c>・<c>XmlElement</c>・TypeConverter を付けず、公開の引数なしコンストラクターと setter を保ちます。
/// </summary>
public class CustomTableColumnSettings : ObservableObject
{
    /// <summary>表示に適用した列の幅・表示順・表示状態が実際に変わったときに、保存先へ変更を知らせる窓口です。</summary>
    internal Action LayoutChanged { get; set; }

    /// <summary>
    /// 一つの列の幅・表示位置・表示状態です。画面が購読するため、変更を同期で同じプロパティ名により通知します。
    /// プロパティ名は user.config の XML の要素名になるため、変えません。
    /// </summary>
    public class ColumnLayout : ObservableObject, ICustomTableColumnLayout
    {
        private int _Width = 50;

        private int _DisplayIndex = -1;

        private Visibility _Visibility;

        public int Width
        {
            get
            {
                return _Width;
            }
            set
            {
                if (_Width != value)
                {
                    _Width = value;
                    RaisePropertyChanged("Width");
                }
            }
        }

        public int DisplayIndex
        {
            get
            {
                return _DisplayIndex;
            }
            set
            {
                if (_DisplayIndex != value)
                {
                    _DisplayIndex = value;
                    RaisePropertyChanged("DisplayIndex");
                }
            }
        }

        public Visibility Visibility
        {
            get
            {
                return _Visibility;
            }
            set
            {
                if (_Visibility != value)
                {
                    _Visibility = value;
                    RaisePropertyChanged("Visibility");
                }
            }
        }
    }

    public enum ViewKind
    {
        STANDARD,
        PLAYLIST,
        FULLSCAN,
        DUPLICATE,
        ENCODING,
        INSTALL,
        ZERO_NOTE,
        CHART_INFO_PARSE_ERROR,
        UNREGISTERED,
        PLAY_HISTORY
    }

    private ViewKind _Kind = ViewKind.STANDARD;

    private ColumnLayout _Status;

    private ColumnLayout _Level;

    private ColumnLayout _EntryLevel;

    private ColumnLayout _Title;

    private ColumnLayout _Artist;

    private ColumnLayout _Genre;

    private ColumnLayout _Mode;

    private ColumnLayout _Tag;

    private ColumnLayout _Url1;

    private ColumnLayout _Url2;

    private ColumnLayout _BaseCandidate;

    private ColumnLayout _AddDate;

    private ColumnLayout _Clear;

    private ColumnLayout _Rank;

    private ColumnLayout _Ranking;

    private ColumnLayout _RankingLastupdate;

    private ColumnLayout _Warning;

    private ColumnLayout _Comment;

    private ColumnLayout _Memo;

    private ColumnLayout _Hash;

    private ColumnLayout _Sha256;

    private ColumnLayout _Folder;

    private ColumnLayout _Path;

    private ColumnLayout _InstallDst;

    private ColumnLayout _InstallDstTitle;

    private ColumnLayout _InstallDstArtist;

    private ColumnLayout _WavHealth;

    private ColumnLayout _BgaHealth;

    private ColumnLayout _MovieHealth;

    private ColumnLayout _PlaylistSymbols;

    private ColumnLayout _CharcterEncoding;

    private ColumnLayout _Rate;

    private ColumnLayout _Score;

    private ColumnLayout _Notes;

    private ColumnLayout _Combo;

    private ColumnLayout _Bp;

    private ColumnLayout _BpPercent;

    private ColumnLayout _ChartDifficulty;

    private ColumnLayout _ChartMainBpm;

    private ColumnLayout _ChartMaxBpm;

    private ColumnLayout _ChartMinBpm;

    private ColumnLayout _ChartDuration;

    private ColumnLayout _ChartJudge;

    private ColumnLayout _ChartJudgePercent;

    private ColumnLayout _ChartFeature;

    private ColumnLayout _ChartLongNotes;

    private ColumnLayout _ChartScratchNotes;

    private ColumnLayout _ChartTotal;

    private ColumnLayout _ChartTotalPerNote;

    private ColumnLayout _ChartDensity;

    private ColumnLayout _ChartPeakDensity;

    private ColumnLayout _ChartEndDensity;

    private ColumnLayout _ChartSoflan;

    private ColumnLayout _PlayHistoryPlayedAt;

    private ColumnLayout _PlayHistoryFolderLabels;

    private ColumnLayout _PlayHistoryBestClear;

    private ColumnLayout _PlayHistoryBestDjLevel;

    private ColumnLayout _PlayHistoryBestRate;

    private ColumnLayout _PlayHistoryBestBp;

    private ColumnLayout _PlayHistoryBestCombo;

    private ColumnLayout _PlayHistoryKind;

    private ColumnLayout _PlayHistoryOpHistory;

    private ColumnLayout _PlayHistoryBestExscore;

    private ColumnLayout _PlayHistoryPlayExscore;

    private ColumnLayout _PlayHistoryPlayClear;

    private ColumnLayout _PlayHistoryPlayBp;

    private ColumnLayout _PlayHistoryPlayCombo;

    private ColumnLayout _PlayHistoryJudges;

    private ColumnLayout _PlayHistoryOption;

    private ColumnLayout _PlayHistoryProvider;

    private ColumnLayout _PlayHistorySource;

    private ColumnLayout _PlayHistoryRawHash;

    private ColumnLayout _PlayHistoryFinalized;

    public ViewKind Kind
    {
        get
        {
            return _Kind;
        }
        set
        {
            if (_Kind != value)
            {
                _Kind = value;
                RaisePropertyChanged("Kind");
            }
        }
    }

    public ColumnLayout Status
    {
        get
        {
            return _Status;
        }
        set
        {
            if (_Status != value)
            {
                _Status = value;
                RaisePropertyChanged("Status");
            }
        }
    }

    public ColumnLayout Level
    {
        get
        {
            return _Level;
        }
        set
        {
            if (_Level != value)
            {
                _Level = value;
                RaisePropertyChanged("Level");
            }
        }
    }

    public ColumnLayout EntryLevel
    {
        get
        {
            return _EntryLevel ??= CreateHiddenLayout(80);
        }
        set
        {
            if (_EntryLevel != value)
            {
                _EntryLevel = value;
                RaisePropertyChanged("EntryLevel");
            }
        }
    }

    public ColumnLayout Title
    {
        get
        {
            return _Title;
        }
        set
        {
            if (_Title != value)
            {
                _Title = value;
                RaisePropertyChanged("Title");
            }
        }
    }

    public ColumnLayout Artist
    {
        get
        {
            return _Artist;
        }
        set
        {
            if (_Artist != value)
            {
                _Artist = value;
                RaisePropertyChanged("Artist");
            }
        }
    }

    public ColumnLayout Genre
    {
        get
        {
            return _Genre;
        }
        set
        {
            if (_Genre != value)
            {
                _Genre = value;
                RaisePropertyChanged("Genre");
            }
        }
    }

    public ColumnLayout Mode
    {
        get
        {
            return _Mode;
        }
        set
        {
            if (_Mode != value)
            {
                _Mode = value;
                RaisePropertyChanged("Mode");
            }
        }
    }

    public ColumnLayout Tag
    {
        get
        {
            return _Tag;
        }
        set
        {
            if (_Tag != value)
            {
                _Tag = value;
                RaisePropertyChanged("Tag");
            }
        }
    }

    public ColumnLayout Url1
    {
        get
        {
            return _Url1;
        }
        set
        {
            if (_Url1 != value)
            {
                _Url1 = value;
                RaisePropertyChanged("Url1");
            }
        }
    }

    public ColumnLayout Url2
    {
        get
        {
            return _Url2;
        }
        set
        {
            if (_Url2 != value)
            {
                _Url2 = value;
                RaisePropertyChanged("Url2");
            }
        }
    }

    /// <summary>
    /// プレイリスト詳細の本体候補列（<c>BASE</c>）の幅・表示位置・表示状態です。この列の設定を持たない保存済みの設定は、
    /// 読込み後の既定値の補完（<see cref="EnsureChartInfoColumnDefaults"/>）が一度だけ補います。表示位置が未設定（負）の間は、補っていない状態です。
    /// </summary>
    public ColumnLayout BaseCandidate
    {
        get
        {
            return _BaseCandidate;
        }
        set
        {
            if (_BaseCandidate != value)
            {
                _BaseCandidate = value;
                RaisePropertyChanged("BaseCandidate");
            }
        }
    }

    /// <summary>
    /// プレイリスト詳細の追加日時列（<c>ADD DATE</c>）の幅・表示位置・表示状態です。この列の設定を持たない保存済みの設定は補完せず、
    /// 初期値の「表示・位置未設定（負）」のまま使います。位置が未設定の列は可視列の末尾に並びます。
    /// </summary>
    public ColumnLayout AddDate
    {
        get { return _AddDate; }
        set { if (_AddDate != value) { _AddDate = value; RaisePropertyChanged(nameof(AddDate)); } }
    }

    public ColumnLayout Clear
    {
        get
        {
            return _Clear;
        }
        set
        {
            if (_Clear != value)
            {
                _Clear = value;
                RaisePropertyChanged("Clear");
            }
        }
    }

    public ColumnLayout Rank
    {
        get
        {
            return _Rank;
        }
        set
        {
            if (_Rank != value)
            {
                _Rank = value;
                RaisePropertyChanged("Rank");
            }
        }
    }

    public ColumnLayout Ranking
    {
        get
        {
            return _Ranking;
        }
        set
        {
            if (_Ranking != value)
            {
                _Ranking = value;
                RaisePropertyChanged("Ranking");
            }
        }
    }

    public ColumnLayout RankingLastupdate
    {
        get
        {
            return _RankingLastupdate;
        }
        set
        {
            if (_RankingLastupdate != value)
            {
                _RankingLastupdate = value;
                RaisePropertyChanged("RankingLastupdate");
            }
        }
    }

    public ColumnLayout Warning
    {
        get
        {
            return _Warning;
        }
        set
        {
            if (_Warning != value)
            {
                _Warning = value;
                RaisePropertyChanged("Warning");
            }
        }
    }

    public ColumnLayout Comment
    {
        get
        {
            return _Comment;
        }
        set
        {
            if (_Comment != value)
            {
                _Comment = value;
                RaisePropertyChanged("Comment");
            }
        }
    }

    public ColumnLayout Memo
    {
        get
        {
            return _Memo;
        }
        set
        {
            if (_Memo != value)
            {
                _Memo = value;
                RaisePropertyChanged("Memo");
            }
        }
    }

    public ColumnLayout Hash
    {
        get
        {
            return _Hash;
        }
        set
        {
            if (_Hash != value)
            {
                _Hash = value;
                RaisePropertyChanged("Hash");
            }
        }
    }

    public ColumnLayout Sha256
    {
        get
        {
            _Sha256 ??= new ColumnLayout
            {
                Width = 480,
                Visibility = Visibility.Hidden
            };
            return _Sha256;
        }
        set
        {
            if (_Sha256 != value)
            {
                _Sha256 = value;
                RaisePropertyChanged("Sha256");
            }
        }
    }

    public ColumnLayout Folder
    {
        get
        {
            return _Folder;
        }
        set
        {
            if (_Folder != value)
            {
                _Folder = value;
                RaisePropertyChanged("Folder");
            }
        }
    }

    public ColumnLayout Path
    {
        get
        {
            return _Path;
        }
        set
        {
            if (_Path != value)
            {
                _Path = value;
                RaisePropertyChanged("Path");
            }
        }
    }

    public ColumnLayout InstallDst
    {
        get
        {
            return _InstallDst;
        }
        set
        {
            if (_InstallDst != value)
            {
                _InstallDst = value;
                RaisePropertyChanged("InstallDst");
            }
        }
    }

    public ColumnLayout InstallDstTitle
    {
        get
        {
            return _InstallDstTitle;
        }
        set
        {
            if (_InstallDstTitle != value)
            {
                _InstallDstTitle = value;
                RaisePropertyChanged("InstallDstTitle");
            }
        }
    }

    public ColumnLayout InstallDstArtist
    {
        get
        {
            return _InstallDstArtist;
        }
        set
        {
            if (_InstallDstArtist != value)
            {
                _InstallDstArtist = value;
                RaisePropertyChanged("InstallDstArtist");
            }
        }
    }

    public ColumnLayout WavHealth
    {
        get
        {
            return _WavHealth;
        }
        set
        {
            if (_WavHealth != value)
            {
                _WavHealth = value;
                RaisePropertyChanged("WavHealth");
            }
        }
    }

    public ColumnLayout BgaHealth
    {
        get
        {
            return _BgaHealth;
        }
        set
        {
            if (_BgaHealth != value)
            {
                _BgaHealth = value;
                RaisePropertyChanged("BgaHealth");
            }
        }
    }

    public ColumnLayout MovieHealth
    {
        get
        {
            return _MovieHealth;
        }
        set
        {
            if (_MovieHealth != value)
            {
                _MovieHealth = value;
                RaisePropertyChanged("MovieHealth");
            }
        }
    }

    public ColumnLayout PlaylistSymbols
    {
        get
        {
            return _PlaylistSymbols;
        }
        set
        {
            if (_PlaylistSymbols != value)
            {
                _PlaylistSymbols = value;
                RaisePropertyChanged("PlaylistSymbols");
            }
        }
    }

    public ColumnLayout CharcterEncoding
    {
        get
        {
            return _CharcterEncoding;
        }
        set
        {
            if (_CharcterEncoding != value)
            {
                _CharcterEncoding = value;
                RaisePropertyChanged("CharcterEncoding");
            }
        }
    }

    public ColumnLayout Rate
    {
        get
        {
            return _Rate;
        }
        set
        {
            if (_Rate != value)
            {
                _Rate = value;
                RaisePropertyChanged("Rate");
            }
        }
    }

    public ColumnLayout Score
    {
        get
        {
            return _Score;
        }
        set
        {
            if (_Score != value)
            {
                _Score = value;
                RaisePropertyChanged("Score");
            }
        }
    }

    public ColumnLayout Notes
    {
        get
        {
            return _Notes;
        }
        set
        {
            if (_Notes != value)
            {
                _Notes = value;
                RaisePropertyChanged("Notes");
            }
        }
    }

    public ColumnLayout Combo
    {
        get
        {
            return _Combo;
        }
        set
        {
            if (_Combo != value)
            {
                _Combo = value;
                RaisePropertyChanged("Combo");
            }
        }
    }

    public ColumnLayout Bp
    {
        get
        {
            return _Bp;
        }
        set
        {
            if (_Bp != value)
            {
                _Bp = value;
                RaisePropertyChanged("Bp");
            }
        }
    }

    /// <summary>BP% 列の独立した表示設定です。旧設定の読込み時は、未設定の表示位置を BP の直後に補います。</summary>
    public ColumnLayout BpPercent
    {
        get { return _BpPercent ??= CreateHiddenLayout(60); }
        set { if (_BpPercent != value) { _BpPercent = value; RaisePropertyChanged(nameof(BpPercent)); } }
    }

    public ColumnLayout ChartDifficulty
    {
        get { return _ChartDifficulty ??= CreateHiddenLayout(80); }
        set { if (_ChartDifficulty != value) { _ChartDifficulty = value; RaisePropertyChanged("ChartDifficulty"); } }
    }

    public ColumnLayout ChartMainBpm
    {
        get { return _ChartMainBpm ??= CreateHiddenLayout(40); }
        set { if (_ChartMainBpm != value) { _ChartMainBpm = value; RaisePropertyChanged("ChartMainBpm"); } }
    }

    public ColumnLayout ChartMaxBpm
    {
        get { return _ChartMaxBpm ??= CreateHiddenLayout(40); }
        set { if (_ChartMaxBpm != value) { _ChartMaxBpm = value; RaisePropertyChanged("ChartMaxBpm"); } }
    }

    public ColumnLayout ChartMinBpm
    {
        get { return _ChartMinBpm ??= CreateHiddenLayout(40); }
        set { if (_ChartMinBpm != value) { _ChartMinBpm = value; RaisePropertyChanged("ChartMinBpm"); } }
    }

    public ColumnLayout ChartDuration
    {
        get { return _ChartDuration ??= CreateHiddenLayout(50); }
        set { if (_ChartDuration != value) { _ChartDuration = value; RaisePropertyChanged("ChartDuration"); } }
    }

    public ColumnLayout ChartJudge
    {
        get { return _ChartJudge ??= CreateHiddenLayout(70); }
        set { if (_ChartJudge != value) { _ChartJudge = value; RaisePropertyChanged("ChartJudge"); } }
    }

    public ColumnLayout ChartJudgePercent
    {
        get { return _ChartJudgePercent ??= CreateHiddenLayout(60); }
        set { if (_ChartJudgePercent != value) { _ChartJudgePercent = value; RaisePropertyChanged("ChartJudgePercent"); } }
    }

    public ColumnLayout ChartFeature
    {
        get { return _ChartFeature ??= CreateHiddenLayout(60); }
        set { if (_ChartFeature != value) { _ChartFeature = value; RaisePropertyChanged("ChartFeature"); } }
    }

    public ColumnLayout ChartLongNotes
    {
        get { return _ChartLongNotes ??= CreateHiddenLayout(40); }
        set { if (_ChartLongNotes != value) { _ChartLongNotes = value; RaisePropertyChanged("ChartLongNotes"); } }
    }

    public ColumnLayout ChartScratchNotes
    {
        get { return _ChartScratchNotes ??= CreateHiddenLayout(40); }
        set { if (_ChartScratchNotes != value) { _ChartScratchNotes = value; RaisePropertyChanged("ChartScratchNotes"); } }
    }

    public ColumnLayout ChartTotal
    {
        get { return _ChartTotal ??= CreateHiddenLayout(40); }
        set { if (_ChartTotal != value) { _ChartTotal = value; RaisePropertyChanged("ChartTotal"); } }
    }

    public ColumnLayout ChartTotalPerNote
    {
        get { return _ChartTotalPerNote ??= CreateHiddenLayout(40); }
        set { if (_ChartTotalPerNote != value) { _ChartTotalPerNote = value; RaisePropertyChanged("ChartTotalPerNote"); } }
    }

    public ColumnLayout ChartDensity
    {
        get { return _ChartDensity ??= CreateHiddenLayout(40); }
        set { if (_ChartDensity != value) { _ChartDensity = value; RaisePropertyChanged("ChartDensity"); } }
    }

    public ColumnLayout ChartPeakDensity
    {
        get { return _ChartPeakDensity ??= CreateHiddenLayout(40); }
        set { if (_ChartPeakDensity != value) { _ChartPeakDensity = value; RaisePropertyChanged("ChartPeakDensity"); } }
    }

    public ColumnLayout ChartEndDensity
    {
        get { return _ChartEndDensity ??= CreateHiddenLayout(40); }
        set { if (_ChartEndDensity != value) { _ChartEndDensity = value; RaisePropertyChanged("ChartEndDensity"); } }
    }

    public ColumnLayout ChartSoflan
    {
        get { return _ChartSoflan ??= CreateHiddenLayout(40); }
        set { if (_ChartSoflan != value) { _ChartSoflan = value; RaisePropertyChanged("ChartSoflan"); } }
    }

    public ColumnLayout PlayHistoryPlayedAt
    {
        get { return _PlayHistoryPlayedAt ??= CreateHiddenLayout(130); }
        set { if (_PlayHistoryPlayedAt != value) { _PlayHistoryPlayedAt = value; RaisePropertyChanged("PlayHistoryPlayedAt"); } }
    }

    public ColumnLayout PlayHistoryFolderLabels
    {
        get { return _PlayHistoryFolderLabels ??= CreateHiddenLayout(90); }
        set { if (_PlayHistoryFolderLabels != value) { _PlayHistoryFolderLabels = value; RaisePropertyChanged("PlayHistoryFolderLabels"); } }
    }

    public ColumnLayout PlayHistoryBestClear
    {
        get { return _PlayHistoryBestClear ??= CreateHiddenLayout(120); }
        set { if (_PlayHistoryBestClear != value) { _PlayHistoryBestClear = value; RaisePropertyChanged("PlayHistoryBestClear"); } }
    }

    public ColumnLayout PlayHistoryBestDjLevel
    {
        get { return _PlayHistoryBestDjLevel ??= CreateHiddenLayout(90); }
        set { if (_PlayHistoryBestDjLevel != value) { _PlayHistoryBestDjLevel = value; RaisePropertyChanged("PlayHistoryBestDjLevel"); } }
    }

    public ColumnLayout PlayHistoryBestRate
    {
        get { return _PlayHistoryBestRate ??= CreateHiddenLayout(90); }
        set { if (_PlayHistoryBestRate != value) { _PlayHistoryBestRate = value; RaisePropertyChanged("PlayHistoryBestRate"); } }
    }

    public ColumnLayout PlayHistoryBestBp
    {
        get { return _PlayHistoryBestBp ??= CreateHiddenLayout(90); }
        set { if (_PlayHistoryBestBp != value) { _PlayHistoryBestBp = value; RaisePropertyChanged("PlayHistoryBestBp"); } }
    }

    public ColumnLayout PlayHistoryBestCombo
    {
        get { return _PlayHistoryBestCombo ??= CreateHiddenLayout(90); }
        set { if (_PlayHistoryBestCombo != value) { _PlayHistoryBestCombo = value; RaisePropertyChanged("PlayHistoryBestCombo"); } }
    }

    public ColumnLayout PlayHistoryKind
    {
        get { return _PlayHistoryKind ??= CreateHiddenLayout(70); }
        set { if (_PlayHistoryKind != value) { _PlayHistoryKind = value; RaisePropertyChanged("PlayHistoryKind"); } }
    }

    public ColumnLayout PlayHistoryOpHistory
    {
        get { return _PlayHistoryOpHistory ??= CreateHiddenLayout(90); }
        set { if (_PlayHistoryOpHistory != value) { _PlayHistoryOpHistory = value; RaisePropertyChanged("PlayHistoryOpHistory"); } }
    }

    public ColumnLayout PlayHistoryBestExscore
    {
        get { return _PlayHistoryBestExscore ??= CreateHiddenLayout(90); }
        set { if (_PlayHistoryBestExscore != value) { _PlayHistoryBestExscore = value; RaisePropertyChanged("PlayHistoryBestExscore"); } }
    }

    public ColumnLayout PlayHistoryPlayExscore
    {
        get { return _PlayHistoryPlayExscore ??= CreateHiddenLayout(100); }
        set { if (_PlayHistoryPlayExscore != value) { _PlayHistoryPlayExscore = value; RaisePropertyChanged("PlayHistoryPlayExscore"); } }
    }

    /// <summary>そのプレイのクリアランプを示す履歴列の設定を保持します。</summary>
    public ColumnLayout PlayHistoryPlayClear
    {
        get { return _PlayHistoryPlayClear ??= CreateHiddenLayout(110); }
        set { if (_PlayHistoryPlayClear != value) { _PlayHistoryPlayClear = value; RaisePropertyChanged(nameof(PlayHistoryPlayClear)); } }
    }

    /// <summary>そのプレイのBPを示す履歴列の設定を保持します。</summary>
    public ColumnLayout PlayHistoryPlayBp
    {
        get { return _PlayHistoryPlayBp ??= CreateHiddenLayout(90); }
        set { if (_PlayHistoryPlayBp != value) { _PlayHistoryPlayBp = value; RaisePropertyChanged(nameof(PlayHistoryPlayBp)); } }
    }

    /// <summary>そのプレイの最大コンボを示す履歴列の設定を保持します。</summary>
    public ColumnLayout PlayHistoryPlayCombo
    {
        get { return _PlayHistoryPlayCombo ??= CreateHiddenLayout(120); }
        set { if (_PlayHistoryPlayCombo != value) { _PlayHistoryPlayCombo = value; RaisePropertyChanged(nameof(PlayHistoryPlayCombo)); } }
    }

    public ColumnLayout PlayHistoryJudges
    {
        get { return _PlayHistoryJudges ??= CreateHiddenLayout(180); }
        set { if (_PlayHistoryJudges != value) { _PlayHistoryJudges = value; RaisePropertyChanged("PlayHistoryJudges"); } }
    }

    public ColumnLayout PlayHistoryOption
    {
        get { return _PlayHistoryOption ??= CreateHiddenLayout(120); }
        set { if (_PlayHistoryOption != value) { _PlayHistoryOption = value; RaisePropertyChanged("PlayHistoryOption"); } }
    }

    public ColumnLayout PlayHistoryProvider
    {
        get { return _PlayHistoryProvider ??= CreateHiddenLayout(70); }
        set { if (_PlayHistoryProvider != value) { _PlayHistoryProvider = value; RaisePropertyChanged("PlayHistoryProvider"); } }
    }

    public ColumnLayout PlayHistorySource
    {
        get { return _PlayHistorySource ??= CreateHiddenLayout(120); }
        set { if (_PlayHistorySource != value) { _PlayHistorySource = value; RaisePropertyChanged("PlayHistorySource"); } }
    }

    public ColumnLayout PlayHistoryRawHash
    {
        get { return _PlayHistoryRawHash ??= CreateHiddenLayout(240); }
        set { if (_PlayHistoryRawHash != value) { _PlayHistoryRawHash = value; RaisePropertyChanged("PlayHistoryRawHash"); } }
    }

    public ColumnLayout PlayHistoryFinalized
    {
        get { return _PlayHistoryFinalized ??= CreateHiddenLayout(70); }
        set { if (_PlayHistoryFinalized != value) { _PlayHistoryFinalized = value; RaisePropertyChanged("PlayHistoryFinalized"); } }
    }

    public CustomTableColumnSettings()
    {
        Status = new ColumnLayout
        {
            Width = 18
        };
        Level = new ColumnLayout
        {
            Width = 50
        };
        EntryLevel = new ColumnLayout
        {
            Width = 80,
            Visibility = Visibility.Hidden
        };
        Title = new ColumnLayout
        {
            Width = 200
        };
        Artist = new ColumnLayout
        {
            Width = 100
        };
        Genre = new ColumnLayout
        {
            Width = 100
        };
        Mode = new ColumnLayout
        {
            Width = 50
        };
        Tag = new ColumnLayout
        {
            Width = 50
        };
        Url1 = new ColumnLayout
        {
            Width = 40
        };
        Url2 = new ColumnLayout
        {
            Width = 40
        };
        Clear = new ColumnLayout
        {
            Width = 90
        };
        Rank = new ColumnLayout
        {
            Width = 60
        };
        Ranking = new ColumnLayout
        {
            Width = 95
        };
        RankingLastupdate = new ColumnLayout
        {
            Width = 95
        };
        Rate = new ColumnLayout
        {
            Width = 60
        };
        Score = new ColumnLayout
        {
            Width = 40
        };
        Notes = new ColumnLayout
        {
            Width = 40
        };
        Combo = new ColumnLayout
        {
            Width = 40
        };
        Bp = new ColumnLayout
        {
            Width = 40
        };
        ChartDifficulty = CreateHiddenLayout(80);
        ChartMainBpm = CreateHiddenLayout(40);
        ChartMaxBpm = CreateHiddenLayout(40);
        ChartMinBpm = CreateHiddenLayout(40);
        ChartDuration = CreateHiddenLayout(60);
        ChartJudge = CreateHiddenLayout(70);
        ChartJudgePercent = CreateHiddenLayout(60);
        ChartFeature = CreateHiddenLayout(60);
        ChartLongNotes = CreateHiddenLayout(40);
        ChartScratchNotes = CreateHiddenLayout(40);
        ChartTotal = CreateHiddenLayout(40);
        ChartTotalPerNote = CreateHiddenLayout(40);
        ChartDensity = CreateHiddenLayout(40);
        ChartPeakDensity = CreateHiddenLayout(40);
        ChartEndDensity = CreateHiddenLayout(40);
        ChartSoflan = CreateHiddenLayout(40);
        Warning = new ColumnLayout
        {
            Width = 200
        };
        Comment = new ColumnLayout
        {
            Width = 200
        };
        Memo = new ColumnLayout
        {
            Width = 200
        };
        Hash = new ColumnLayout
        {
            Width = 240
        };
        Sha256 = new ColumnLayout
        {
            Width = 480,
            Visibility = Visibility.Hidden
        };
        Folder = new ColumnLayout
        {
            Width = 140
        };
        Path = new ColumnLayout
        {
            Width = 250
        };
        InstallDst = new ColumnLayout
        {
            Width = 250
        };
        InstallDstTitle = new ColumnLayout
        {
            Width = 200
        };
        InstallDstArtist = new ColumnLayout
        {
            Width = 100
        };
        WavHealth = new ColumnLayout
        {
            Width = 40
        };
        BgaHealth = new ColumnLayout
        {
            Width = 40
        };
        MovieHealth = new ColumnLayout
        {
            Width = 40
        };
        CharcterEncoding = new ColumnLayout
        {
            Width = 130
        };
        PlaylistSymbols = new ColumnLayout
        {
            Width = 70
        };
        ApplyColumnOrder(GetColumnLayoutsForCurrentKind());
        // 引数なしのコンストラクターは、旧設定に保存値がない列を検出できるように、これらの位置を未設定のままにする。
        BaseCandidate = CreateHiddenLayout(40);
        AddDate = new ColumnLayout { Width = 130 };
        BpPercent = CreateHiddenLayout(60);
    }

    public CustomTableColumnSettings(ViewKind type)
        : this()
    {
        Kind = type;
        switch (type)
        {
            case ViewKind.STANDARD:
                ApplyVisibleColumnOrder(
                    Status,
                    Title,
                    Artist,
                    Genre,
                    Mode,
                    Folder,
                    Path,
                    Clear,
                    Rank,
                    Rate,
                    Bp,
                    Level,
                    ChartDifficulty,
                    ChartJudge,
                    ChartJudgePercent,
                    Notes,
                    ChartLongNotes,
                    ChartScratchNotes,
                    ChartMainBpm,
                    ChartMinBpm,
                    ChartMaxBpm,
                    ChartSoflan,
                    ChartTotal,
                    ChartTotalPerNote,
                    ChartDuration,
                    ChartFeature,
                    ChartDensity,
                    ChartPeakDensity,
                    ChartEndDensity,
                    PlaylistSymbols);
                break;
            case ViewKind.UNREGISTERED:
                ApplyVisibleColumnOrder(
                    Status,
                    Warning,
                    Title,
                    Artist,
                    Genre,
                    Mode,
                    Folder,
                    Path,
                    PlaylistSymbols,
                    CharcterEncoding);
                break;
            case ViewKind.ZERO_NOTE:
                ApplyVisibleColumnOrder(
                    Status,
                    Title,
                    Artist,
                    Mode,
                    Warning,
                    Notes,
                    PlaylistSymbols,
                    Folder,
                    Path,
                    Hash);
                break;
            case ViewKind.CHART_INFO_PARSE_ERROR:
                ApplyVisibleColumnOrder(
                    Status,
                    PlaylistSymbols,
                    WavHealth,
                    BgaHealth,
                    MovieHealth,
                    Warning,
                    Title,
                    Artist,
                    Mode,
                    Folder,
                    Path,
                    Hash);
                break;
            case ViewKind.PLAYLIST:
                {
                    ApplyVisibleColumnOrder(
                        Status,
                        Folder,
                        Title,
                        Artist,
                        Url1,
                        Url2,
                        BaseCandidate,
                        Comment,
                        Clear,
                        Rank,
                        Rate,
                        Bp,
                        ChartJudge,
                        ChartJudgePercent,
                        Notes,
                        ChartLongNotes,
                        ChartScratchNotes,
                        ChartMainBpm,
                        ChartMinBpm,
                        ChartMaxBpm,
                        ChartSoflan,
                        ChartTotal,
                        ChartTotalPerNote,
                        ChartDuration,
                        ChartFeature,
                        ChartDensity,
                        ChartPeakDensity,
                        ChartEndDensity,
                        PlaylistSymbols,
                        AddDate);
                    Folder.Width = 80;
                    break;
                }
            case ViewKind.FULLSCAN:
                {
                    ApplyInstallAndFullScanDefaults();
                    break;
                }
            case ViewKind.DUPLICATE:
                ApplyVisibleColumnOrder(
                    Status,
                    PlaylistSymbols,
                    WavHealth,
                    BgaHealth,
                    MovieHealth,
                    Warning,
                    Hash,
                    Title,
                    Artist,
                    Mode,
                    Path,
                    Folder);
                break;
            case ViewKind.ENCODING:
                ApplyVisibleColumnOrder(
                    Status,
                    CharcterEncoding,
                    Title,
                    Artist,
                    Genre,
                    Mode,
                    Folder,
                    Path);
                break;
            case ViewKind.INSTALL:
                {
                    ApplyInstallAndFullScanDefaults();
                    break;
                }
            case ViewKind.PLAY_HISTORY:
                {
                    ApplyPlayHistoryDefaults();
                    break;
                }
        }
        if (type != ViewKind.PLAY_HISTORY)
        {
            EnsureBpPercentColumnDefaults();
        }
    }

    private ColumnLayout[] GetColumnLayoutsForCurrentKind()
    {
        return Kind == ViewKind.PLAY_HISTORY ? GetPlayHistoryColumnLayouts() : GetMainColumnLayouts();
    }

    private ColumnLayout[] GetColumnLayoutsForVisibilityReset()
    {
        return Kind == ViewKind.PLAY_HISTORY
            ? [.. GetMainColumnLayouts(), .. GetPlayHistoryColumnLayouts()]
            : GetMainColumnLayouts();
    }

    private ColumnLayout[] GetMainColumnLayouts()
    {
        return
        [
            Status,
            EntryLevel,
            Title,
            Artist,
            Genre,
            Mode,
            Tag,
            Url1,
            Url2,
            BaseCandidate,
            Warning,
            Comment,
            Memo,
            Hash,
            Sha256,
            Folder,
            Path,
            InstallDst,
            InstallDstTitle,
            InstallDstArtist,
            WavHealth,
            BgaHealth,
            MovieHealth,
            PlaylistSymbols,
            Level,
            ChartDifficulty,
            ChartMainBpm,
            ChartMaxBpm,
            ChartMinBpm,
            ChartDuration,
            ChartJudge,
            ChartJudgePercent,
            ChartFeature,
            Notes,
            ChartLongNotes,
            ChartScratchNotes,
            ChartTotal,
            ChartTotalPerNote,
            ChartDensity,
            ChartPeakDensity,
            ChartEndDensity,
            ChartSoflan,
            Clear,
            Rank,
            Rate,
            Ranking,
            RankingLastupdate,
            Score,
            Combo,
            Bp,
            _BpPercent,
            CharcterEncoding,
            AddDate
        ];
    }

    private ColumnLayout[] GetPlayHistoryColumnLayouts()
    {
        return
        [
            PlayHistoryPlayedAt,
            PlayHistoryFolderLabels,
            Title,
            Artist,
            PlayHistoryBestClear,
            PlayHistoryBestDjLevel,
            PlayHistoryBestRate,
            PlayHistoryBestExscore,
            PlayHistoryBestBp,
            PlayHistoryBestCombo,
            PlayHistoryKind,
            PlayHistoryOption,
            PlayHistoryOpHistory,
            PlayHistoryPlayExscore,
            PlayHistoryJudges,
            Sha256,
            PlayHistoryProvider,
            PlayHistorySource,
            PlayHistoryRawHash,
            PlayHistoryFinalized,
            Hash,
            PlayHistoryPlayClear,
            PlayHistoryPlayBp,
            PlayHistoryPlayCombo
        ];
    }

    private void ApplyPlayHistoryDefaults()
    {
        ApplyVisibleColumnOrder(
            PlayHistoryPlayedAt,
            PlayHistoryFolderLabels,
            Title,
            PlayHistoryBestClear,
            PlayHistoryBestDjLevel,
            PlayHistoryBestRate,
            PlayHistoryBestExscore,
            PlayHistoryBestBp,
            PlayHistoryBestCombo,
            PlayHistoryKind,
            PlayHistoryOption,
            PlayHistoryOpHistory,
            PlayHistoryPlayClear,
            PlayHistoryPlayExscore,
            PlayHistoryPlayBp,
            PlayHistoryPlayCombo,
            PlayHistoryJudges);
    }

    private void ApplyInstallAndFullScanDefaults()
    {
        ApplyVisibleColumnOrder(
            Status,
            PlaylistSymbols,
            WavHealth,
            BgaHealth,
            MovieHealth,
            Warning,
            InstallDst,
            InstallDstTitle,
            Title,
            InstallDstArtist,
            Artist,
            Mode,
            Folder,
            Path,
            Hash);
    }

    private void ApplyVisibleColumnOrder(params ColumnLayout[] visibleLayouts)
    {
        foreach (ColumnLayout layout in GetColumnLayoutsForVisibilityReset())
        {
            if (layout != null) { layout.Visibility = Visibility.Hidden; }
        }
        foreach (ColumnLayout layout in visibleLayouts)
        {
            layout.Visibility = Visibility.Visible;
        }
        ApplyColumnOrder(visibleLayouts);
    }

    private void ApplyColumnOrder(params ColumnLayout[] firstLayouts)
    {
        int displayIndex = 0;
        foreach (ColumnLayout layout in firstLayouts)
        {
            if (layout != null) { layout.DisplayIndex = displayIndex++; }
        }
        foreach (ColumnLayout layout in GetColumnLayoutsForCurrentKind())
        {
            if (layout != null && !ReferenceEquals(layout, _BpPercent) && Array.IndexOf(firstLayouts, layout) < 0)
            {
                layout.DisplayIndex = displayIndex++;
            }
        }
    }

    public void EnsureChartInfoColumnDefaults(ViewKind type)
    {
        Kind = type;
        EnsureStatusColumnDefaults();
        EnsureBaseCandidateColumnDefaults(type);
        EnsureBpPercentColumnDefaults();
        _ = EntryLevel;
        _ = ChartDifficulty;
        _ = ChartMainBpm;
        _ = ChartMaxBpm;
        _ = ChartMinBpm;
        _ = ChartDuration;
        _ = ChartJudge;
        _ = ChartJudgePercent;
        _ = ChartFeature;
        _ = ChartLongNotes;
        _ = ChartScratchNotes;
        _ = ChartTotal;
        _ = ChartTotalPerNote;
        _ = ChartDensity;
        _ = ChartPeakDensity;
        _ = ChartEndDensity;
        _ = ChartSoflan;
    }

    /// <summary>履歴で使う欠損列だけを補い、MD5も既存Hash設定の幅・表示・順序を保持して未設定位置だけ付番します。</summary>
    public void EnsurePlayHistoryColumnDefaults()
    {
        Kind = ViewKind.PLAY_HISTORY;
        _ = PlayHistoryPlayedAt;
        _ = PlayHistoryFolderLabels;
        _ = PlayHistoryBestClear;
        _ = PlayHistoryBestDjLevel;
        _ = PlayHistoryBestRate;
        _ = PlayHistoryBestBp;
        _ = PlayHistoryBestCombo;
        _ = PlayHistoryKind;
        _ = PlayHistoryOpHistory;
        _ = PlayHistoryBestExscore;
        _ = PlayHistoryPlayExscore;
        _ = PlayHistoryJudges;
        _ = PlayHistoryOption;
        _ = PlayHistoryProvider;
        _ = PlayHistorySource;
        _ = PlayHistoryRawHash;
        _ = PlayHistoryFinalized;
        EnsureMissingDisplayIndexes();
    }

    private void EnsureMissingDisplayIndexes()
    {
        ColumnLayout[] layouts = GetColumnLayoutsForCurrentKind();
        int displayIndex = -1;
        foreach (ColumnLayout layout in layouts)
        {
            if (layout != null && layout.DisplayIndex > displayIndex)
            {
                displayIndex = layout.DisplayIndex;
            }
        }
        foreach (ColumnLayout layout in layouts)
        {
            if (layout != null && layout.DisplayIndex < 0)
            {
                layout.DisplayIndex = ++displayIndex;
            }
        }
    }

    private static ColumnLayout CreateHiddenLayout(int width)
    {
        return new ColumnLayout
        {
            Width = width,
            Visibility = Visibility.Hidden
        };
    }

    /// <summary>
    /// 本体候補列の設定を持たない保存済みの設定へ、この列を一度だけ補います。表示位置が未設定（負）のときだけを補っていない状態とみなすため、
    /// 補った後に利用者が変えた位置・表示状態は、読込みごとの補完で上書きしません。
    /// プレイリスト詳細（<see cref="ViewKind.PLAYLIST"/>）は表示する状態で <c>Url2</c> の直後へ置き、それより後ろの列の表示位置を一つずつ後ろへずらします。
    /// 他の表示種別は非表示のまま末尾の位置を与え、他の列の幅・表示状態・前後関係を変えません。
    /// </summary>
    private void EnsureBaseCandidateColumnDefaults(ViewKind type)
    {
        if (_BaseCandidate != null && _BaseCandidate.DisplayIndex >= 0)
        {
            return;
        }
        ColumnLayout layout = _BaseCandidate ??= new ColumnLayout();
        layout.Width = 40;
        layout.Visibility = type == ViewKind.PLAYLIST ? Visibility.Visible : Visibility.Hidden;
        InsertMissingColumnPosition(layout, type == ViewKind.PLAYLIST ? Url2 : null);
    }

    private void EnsureBpPercentColumnDefaults()
    {
        if (BpPercent.DisplayIndex < 0)
        {
            InsertMissingColumnPosition(BpPercent, Bp, keepAnchorTies: true);
        }
    }

    private void InsertMissingColumnPosition(ColumnLayout layout, ColumnLayout anchor, bool keepAnchorTies = false)
    {
        ColumnLayout[] existing = GetMainColumnLayouts();
        int anchorIndex = anchor?.DisplayIndex ?? -1;
        if (anchorIndex < 0)
        {
            layout.DisplayIndex = existing.Max(other => other?.DisplayIndex ?? -1) + 1;
            return;
        }
        // 可視列の移動で同じ位置が残る場合は、列定義の同順位の順序を使って隣接させる。
        if (keepAnchorTies && existing.Any(other => !ReferenceEquals(other, anchor) && other?.DisplayIndex == anchorIndex))
        {
            layout.DisplayIndex = anchorIndex;
            return;
        }
        foreach (ColumnLayout other in existing)
        {
            if (other?.DisplayIndex > anchorIndex)
            {
                other.DisplayIndex++;
            }
        }
        layout.DisplayIndex = anchorIndex + 1;
    }

    private void EnsureStatusColumnDefaults()
    {
        if (_Status == null)
        {
            Status = new ColumnLayout();
        }
        Status.Width = 18;
        Status.Visibility = Visibility.Visible;
        Status.DisplayIndex = 0;
    }
}
