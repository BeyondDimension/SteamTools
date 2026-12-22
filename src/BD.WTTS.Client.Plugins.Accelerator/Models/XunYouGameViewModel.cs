namespace BD.WTTS.Models;

[MP2Obj(MP2SerializeLayout.Explicit)]
public partial class XunYouGameViewModel : ReactiveSerializationObject, IReactiveObject
{
    XunYouPicInfo? picInfo;
    uint pingValue;
    bool pingValueIsInvalid;
    float pingSpeedLoss;
    bool isAccelerating;
    XunYouGameArea? selectedArea;
    XunYouGameServer? selectedServer;

    /// <inheritdoc cref="XunYouGame"/>
    [MP2Key(0), JsonPropertyOrder(0)]
    public XunYouGame Model { get; set; } = model;

    /// <summary>
    /// PicInfo
    /// </summary>
    [XmlIgnore, IgnoreDataMember, SystemTextJsonIgnore, NewtonsoftJsonIgnore, MPIgnore, MP2Ignore]
    public XunYouPicInfo? PicInfo
    {
        get => picInfo;
        set
        {
            if (EqualityComparer<XunYouPicInfo?>.Default.Equals(picInfo, value))
                return;

            this.RaiseAndSetIfChanged(ref picInfo, value);
            this.RaisePropertyChanged(nameof(CoverImageUrl));
            this.RaisePropertyChanged(nameof(HeroCoverImageUrl));
            this.RaisePropertyChanged(nameof(BestIconUrl));
        }
    }

    /// <summary>
    /// 加速延迟
    /// </summary>
    [XmlIgnore, IgnoreDataMember, SystemTextJsonIgnore, NewtonsoftJsonIgnore, MPIgnore, MP2Ignore]
    public uint PingValue
    {
        get => pingValue;
        set
        {
            if (EqualityComparer<uint>.Default.Equals(pingValue, value))
                return;

            this.RaiseAndSetIfChanged(ref pingValue, value);
            this.RaisePropertyChanged(nameof(PingDisplayText));
            this.RaisePropertyChanged(nameof(StatusBadgeText));
        }
    }

    /// <summary>
    /// 加速延迟是否无效
    /// </summary>
    [XmlIgnore, IgnoreDataMember, SystemTextJsonIgnore, NewtonsoftJsonIgnore, MPIgnore, MP2Ignore]
    public bool PingValueIsInvalid
    {
        get => pingValueIsInvalid;
        set
        {
            if (EqualityComparer<bool>.Default.Equals(pingValueIsInvalid, value))
                return;

            this.RaiseAndSetIfChanged(ref pingValueIsInvalid, value);
            this.RaisePropertyChanged(nameof(PingDisplayText));
            this.RaisePropertyChanged(nameof(StatusBadgeText));
        }
    }

    /// <summary>
    /// 设置加速延迟
    /// </summary>
    /// <param name="value"></param>
    public void SetPingValue(uint value)
    {
        PingValueIsInvalid = value >= 1000;
        if (PingValueIsInvalid) // 延迟大于等于1000，就显示--
            PingValue = default;
        else
            PingValue = value;
    }

    /// <summary>
    /// 加速丢包率
    /// </summary>
    [XmlIgnore, IgnoreDataMember, SystemTextJsonIgnore, NewtonsoftJsonIgnore, MPIgnore, MP2Ignore]
    public float PingSpeedLoss
    {
        get => pingSpeedLoss;
        set
        {
            if (EqualityComparer<float>.Default.Equals(pingSpeedLoss, value))
                return;

            this.RaiseAndSetIfChanged(ref pingSpeedLoss, value);
            this.RaisePropertyChanged(nameof(PingLossDisplayText));
        }
    }

    XunYouGameInfo? _GameInfo;

    /// <summary>
    /// 游戏信息
    /// </summary>
    [XmlIgnore, IgnoreDataMember, SystemTextJsonIgnore, NewtonsoftJsonIgnore, MPIgnore, MP2Ignore]
    public XunYouGameInfo? GameInfo
    {
        get => _GameInfo;
        set
        {
            _GameInfo = value;
            this.RaisePropertyChanged();
            this.RaisePropertyChanged(nameof(ShowStart));
        }
    }

    /// <inheritdoc cref="XunYouGameInfo.ShowStart"/>
    [XmlIgnore, IgnoreDataMember, SystemTextJsonIgnore, NewtonsoftJsonIgnore, MPIgnore, MP2Ignore]
    public bool ShowStart => IsAccelerated && (GameInfo != null && GameInfo.ShowStart);

    /// <summary>
    /// 是否正在加速等待
    /// </summary>
    [MP2Ignore, SystemTextJsonIgnore]
    public bool IsAccelerating
    {
        get => isAccelerating;
        set
        {
            if (EqualityComparer<bool>.Default.Equals(isAccelerating, value))
                return;

            this.RaiseAndSetIfChanged(ref isAccelerating, value);
            this.RaisePropertyChanged(nameof(IsActive));
            this.RaisePropertyChanged(nameof(StatusBadgeText));
        }
    }

    /// <summary>
    /// 加速进度
    /// </summary>
    [Reactive]
    [MP2Ignore, SystemTextJsonIgnore]
    public partial int AcceleratingProgress { get; set; }

    bool _IsAccelerated;

    /// <summary>
    /// 是否已加速
    /// </summary>
    [MP2Ignore, SystemTextJsonIgnore]
    public bool IsAccelerated
    {
        get => _IsAccelerated;
        set
        {
            if (_IsAccelerated != value)
            {
                _IsAccelerated = value;
                this.RaisePropertyChanged();
                this.RaisePropertyChanged(nameof(ShowStart));
                this.RaisePropertyChanged(nameof(IsActive));
                this.RaisePropertyChanged(nameof(StatusBadgeText));
            }
        }
    }

    [XmlIgnore, IgnoreDataMember, SystemTextJsonIgnore, NewtonsoftJsonIgnore, MPIgnore, MP2Ignore]
    public bool IsActive => IsAccelerating || IsAccelerated;

    [XmlIgnore, IgnoreDataMember, SystemTextJsonIgnore, NewtonsoftJsonIgnore, MPIgnore, MP2Ignore]
    public string CoverImageUrl => PicInfo?.Small?.Url ?? PicInfo?.Large?.Url ?? PicUrl ?? string.Empty;

    [XmlIgnore, IgnoreDataMember, SystemTextJsonIgnore, NewtonsoftJsonIgnore, MPIgnore, MP2Ignore]
    public string HeroCoverImageUrl => PicInfo?.Large?.Url ?? PicInfo?.Small?.Url ?? PicUrl ?? string.Empty;

    [XmlIgnore, IgnoreDataMember, SystemTextJsonIgnore, NewtonsoftJsonIgnore, MPIgnore, MP2Ignore]
    public string BestIconUrl => PicInfo?.Icon?.Url ?? IconUrl ?? string.Empty;

    [XmlIgnore, IgnoreDataMember, SystemTextJsonIgnore, NewtonsoftJsonIgnore, MPIgnore, MP2Ignore]
    public string AreaDisplayText
    {
        get
        {
            if (string.IsNullOrWhiteSpace(SelectedArea?.Name))
                return Strings.GameAccelerator_AreaNotSelected;

            return string.IsNullOrWhiteSpace(SelectedServer?.Name)
                ? SelectedArea.Name
                : $"{SelectedArea.Name} · {SelectedServer.Name}";
        }
    }

    [XmlIgnore, IgnoreDataMember, SystemTextJsonIgnore, NewtonsoftJsonIgnore, MPIgnore, MP2Ignore]
    public string PingDisplayText => PingValueIsInvalid || PingValue == 0 ? "-- ms" : $"{PingValue} ms";

    [XmlIgnore, IgnoreDataMember, SystemTextJsonIgnore, NewtonsoftJsonIgnore, MPIgnore, MP2Ignore]
    public string PingLossDisplayText => $"{PingSpeedLoss:0.#}%";

    [XmlIgnore, IgnoreDataMember, SystemTextJsonIgnore, NewtonsoftJsonIgnore, MPIgnore, MP2Ignore]
    public string StatusBadgeText => IsAccelerating
        ? Strings.GameAccelerator_Status_Connecting
        : PingValueIsInvalid || PingValue == 0
            ? Strings.GameAccelerator_Status_Accelerated
            : $"{Strings.GameAccelerator_Status_Accelerated} · {PingValue} ms";

    [Reactive]
    [XmlIgnore, IgnoreDataMember, SystemTextJsonIgnore, NewtonsoftJsonIgnore, MPIgnore, MP2Ignore]
    public partial DateTimeOffset? AccelerationStartedAt { get; set; }

    /// <summary>
    /// 是否正在停止加速等待
    /// </summary>
    [Reactive]
    [MP2Ignore, SystemTextJsonIgnore]
    public partial bool IsStopAccelerating { get; set; }

    /// <summary>
    /// 最后加速时间
    /// </summary>
    [Reactive]
    [MP2Key(1), JsonPropertyOrder(1)]

    public partial DateTimeOffset? LastAccelerateTime { get; set; }

    /// <summary>
    /// 加速的区服
    /// </summary>
    [MP2Key(2), JsonPropertyOrder(2)]
    public XunYouGameArea? SelectedArea
    {
        get => selectedArea;
        set
        {
            if (EqualityComparer<XunYouGameArea?>.Default.Equals(selectedArea, value))
                return;

            this.RaiseAndSetIfChanged(ref selectedArea, value);
            this.RaisePropertyChanged(nameof(AreaDisplayText));
        }
    }

    /// <summary>
    /// 加速的区服服务器
    /// </summary>
    [MP2Key(3), JsonPropertyOrder(3)]
    public XunYouGameServer? SelectedServer
    {
        get => selectedServer;
        set
        {
            if (EqualityComparer<XunYouGameServer?>.Default.Equals(selectedServer, value))
                return;

            this.RaiseAndSetIfChanged(ref selectedServer, value);
            this.RaisePropertyChanged(nameof(AreaDisplayText));
        }
    }
}

/// <summary>
/// <see cref="XunYouGame"/> 的视图模型
/// </summary>
sealed partial class XunYouGameViewModel(XunYouGame model) : ReactiveSerializationObject
{
    /// <summary>
    /// Initializes a new instance of the <see cref="XunYouGameViewModel"/> class.
    /// </summary>
    [MP2Constructor, SystemTextJsonConstructor]
    public XunYouGameViewModel() : this(new())
    {
    }

    /// <summary>
    /// ViewModel => Model
    /// </summary>
    /// <param name="vm"></param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static implicit operator XunYouGame(XunYouGameViewModel vm) => vm.Model;

    /// <summary>
    /// Model => ViewModel
    /// </summary>
    /// <param name="model"></param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static implicit operator XunYouGameViewModel(XunYouGame model) => new(model);

    /// <inheritdoc cref="XunYouGame.Id"/>
    [XmlIgnore, IgnoreDataMember, SystemTextJsonIgnore, NewtonsoftJsonIgnore, MPIgnore, MP2Ignore]
    public int Id { get => Model.Id; set => Model.Id = value; }

    /// <inheritdoc cref="XunYouGame.Name"/>
    [XmlIgnore, IgnoreDataMember, SystemTextJsonIgnore, NewtonsoftJsonIgnore, MPIgnore, MP2Ignore]
    public string? Name { get => Model.Name; set => Model.Name = value; }

    /// <inheritdoc cref="XunYouGame.IconUrl"/>
    [XmlIgnore, IgnoreDataMember, SystemTextJsonIgnore, NewtonsoftJsonIgnore, MPIgnore, MP2Ignore]
    public string? IconUrl { get => Model.IconUrl; set => Model.IconUrl = value; }

    /// <inheritdoc cref="XunYouGame.PicUrl"/>
    [XmlIgnore, IgnoreDataMember, SystemTextJsonIgnore, NewtonsoftJsonIgnore, MPIgnore, MP2Ignore]
    public string? PicUrl { get => Model.PicUrl; set => Model.PicUrl = value; }

    /// <inheritdoc cref="XunYouGame.PicMD5"/>
    [XmlIgnore, IgnoreDataMember, SystemTextJsonIgnore, NewtonsoftJsonIgnore, MPIgnore, MP2Ignore]
    public string? PicMD5 { get => Model.PicMD5; set => Model.PicMD5 = value; }

    /// <inheritdoc cref="XunYouGame.LogoUrl"/>
    [XmlIgnore, IgnoreDataMember, SystemTextJsonIgnore, NewtonsoftJsonIgnore, MPIgnore, MP2Ignore]
    public string? LogoUrl { get => Model.LogoUrl; set => Model.LogoUrl = value; }

    /// <inheritdoc cref="XunYouGame.LogoMD5"/>
    [XmlIgnore, IgnoreDataMember, SystemTextJsonIgnore, NewtonsoftJsonIgnore, MPIgnore, MP2Ignore]
    public string? LogoMD5 { get => Model.LogoMD5; set => Model.LogoMD5 = value; }

    /// <inheritdoc />
    public override string ToString() => Model.ToString()!;
}

sealed class LastAccelerateTimeComparer : IComparer<XunYouGameViewModel>
{
    public int Compare(XunYouGameViewModel? x, XunYouGameViewModel? y)
    {
        if (ReferenceEquals(x, y))
            return 0;
        if (x is null)
            return 1;
        if (y is null)
            return -1;

        var order = y.IsAccelerating.CompareTo(x.IsAccelerating);
        if (order == 0)
            order = y.IsAccelerated.CompareTo(x.IsAccelerated);
        if (order == 0)
            order = Nullable.Compare(y.LastAccelerateTime, x.LastAccelerateTime);
        if (order == 0 && !x.LastAccelerateTime.HasValue && GameAcceleratorSettings.MyGames.Value?.Keys is { } keys)
            order = keys.IndexOf(x.Id).CompareTo(keys.IndexOf(y.Id));

        return order != 0 ? order : x.Id.CompareTo(y.Id);
    }
}
