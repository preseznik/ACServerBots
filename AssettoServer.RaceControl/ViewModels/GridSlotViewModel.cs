using System.Collections.ObjectModel;
using AssettoServer.RaceControl.Core.Configuration;
using AssettoServer.RaceControl.Core.Models;
using AssettoServer.RaceControl.Infrastructure;

namespace AssettoServer.RaceControl.ViewModels;

public sealed class GridSlotViewModel : ObservableObject
{
    private readonly IReadOnlyList<AcCar> _cars;
    private readonly string _savedCarId;
    private readonly string _savedSkinId;
    private int _index;
    private AcCar? _selectedCar;
    private AcSkin? _selectedSkin;
    private ObservableCollection<AcSkin> _skins = [];
    private string _driverName;
    private string _teamName;
    private string _nationCode;
    private int _ballastKg;
    private int _restrictorPercent;
    private double? _difficulty;
    private double? _aggression;
    private SlotMode _mode;
    private FpsTeamAssignment _fpsTeam;
    private string _driverSteamIdsText;

    public GridSlotViewModel(GridSlotPreset slot, IReadOnlyList<AcCar> cars, int index)
    {
        _cars = cars;
        _savedCarId = slot.CarId;
        _savedSkinId = slot.SkinId;
        _index = index;
        _driverName = slot.DriverName;
        _teamName = slot.TeamName;
        _nationCode = slot.NationCode;
        _ballastKg = slot.BallastKg;
        _restrictorPercent = slot.RestrictorPercent;
        _difficulty = slot.Difficulty;
        _aggression = slot.Aggression;
        _mode = slot.Mode;
        _fpsTeam = slot.FpsTeam;
        _driverSteamIdsText = SteamIds.Format(slot.DriverSteamIds);
        _selectedCar = string.IsNullOrWhiteSpace(slot.CarId) ? cars.FirstOrDefault()
            : cars.FirstOrDefault(car => car.Id.Equals(slot.CarId, StringComparison.OrdinalIgnoreCase));
        RefreshSkins(slot.SkinId);
    }

    public int Index
    {
        get => _index;
        set => SetProperty(ref _index, value);
    }

    public IReadOnlyList<AcCar> Cars => _cars;
    public ObservableCollection<AcSkin> Skins
    {
        get => _skins;
        private set => SetProperty(ref _skins, value);
    }

    public AcCar? SelectedCar
    {
        get => _selectedCar;
        set
        {
            // A picker can clear its selection when the catalog is refreshed.
            if (value is null)
                return;

            string? skinId = _selectedCar is null ? _savedSkinId : SelectedSkinId;
            if (SetProperty(ref _selectedCar, value))
            {
                RefreshSkins(skinId);
                OnPropertyChanged(nameof(SelectedCarId));
                OnPropertyChanged(nameof(UnavailableCarLabel));
                OnPropertyChanged(nameof(CarDetails));
            }
        }
    }

    public string? SelectedCarId => SelectedCar?.Id;

    public string? UnavailableCarLabel => SelectedCar is null && !string.IsNullOrWhiteSpace(_savedCarId)
        ? $"Unavailable: {_savedCarId}"
        : null;

    public AcSkin? SelectedSkin
    {
        get => _selectedSkin;
        set
        {
            if (SetProperty(ref _selectedSkin, value))
            {
                OnPropertyChanged(nameof(SelectedSkinId));
            }
        }
    }

    public string? SelectedSkinId
    {
        get => SelectedSkin?.Id;
        set => SelectedSkin = Skins.FirstOrDefault(skin => skin.Id.Equals(value, StringComparison.OrdinalIgnoreCase));
    }

    public string DriverName
    {
        get => _driverName;
        set
        {
            if (SetProperty(ref _driverName, value))
                OnPropertyChanged(nameof(DriverDisplayName));
        }
    }

    private string? _liveDriverName;

    /// <summary>
    /// The real player driving this row on the running server, or null. Display only: the configured
    /// DriverName (what's written to the entry list) is never overwritten.
    /// </summary>
    public string? LiveDriverName
    {
        get => _liveDriverName;
        set
        {
            if (SetProperty(ref _liveDriverName, string.IsNullOrWhiteSpace(value) ? null : value))
            {
                OnPropertyChanged(nameof(DriverDisplayName));
                OnPropertyChanged(nameof(HasLiveDriver));
            }
        }
    }

    public bool HasLiveDriver => LiveDriverName is not null;
    public string DriverDisplayName => LiveDriverName ?? DriverName;

    public string TeamName
    {
        get => _teamName;
        set => SetProperty(ref _teamName, value);
    }

    public string NationCode
    {
        get => _nationCode;
        set => SetProperty(ref _nationCode, value);
    }

    public int BallastKg
    {
        get => _ballastKg;
        set => SetProperty(ref _ballastKg, value);
    }

    public int RestrictorPercent
    {
        get => _restrictorPercent;
        set => SetProperty(ref _restrictorPercent, value);
    }

    public double? Difficulty
    {
        get => _difficulty;
        set => SetProperty(ref _difficulty, value);
    }

    public double? Aggression
    {
        get => _aggression;
        set => SetProperty(ref _aggression, value);
    }

    public SlotMode Mode
    {
        get => _mode;
        set => SetProperty(ref _mode, value);
    }

    public FpsTeamAssignment FpsTeam
    {
        get => _fpsTeam;
        set => SetProperty(ref _fpsTeam, value);
    }

    /// <summary>Steam IDs of the drivers this car is reserved for, separated by ; , or spaces.</summary>
    public string DriverSteamIdsText
    {
        get => _driverSteamIdsText;
        set
        {
            if (SetProperty(ref _driverSteamIdsText, value))
                OnPropertyChanged(nameof(IsReserved));
        }
    }

    public bool IsReserved => SteamIds.Parse(DriverSteamIdsText).Count > 0;

    public string CarDetails => SelectedCar is null
        ? string.Empty
        : $"{SelectedCar.MassKg:0} kg  •  {SelectedCar.PowerHp:0} hp  •  {SelectedCar.TopSpeedKmh:0} km/h";

    public GridSlotPreset ToPreset() => new()
    {
        CarId = SelectedCar?.Id ?? _savedCarId,
        SkinId = SelectedCar is null ? _savedSkinId : SelectedSkin?.Id ?? string.Empty,
        DriverName = DriverName,
        TeamName = TeamName,
        NationCode = NationCode,
        BallastKg = BallastKg,
        RestrictorPercent = RestrictorPercent,
        Difficulty = Difficulty,
        Aggression = Aggression,
        Mode = Mode,
        FpsTeam = FpsTeam,
        DriverSteamIds = SteamIds.Parse(DriverSteamIdsText),
    };

    private void RefreshSkins(string? selectedSkinId)
    {
        Skins = _selectedCar is null
            ? []
            : new ObservableCollection<AcSkin>(_selectedCar.Skins);
        SelectedSkin = Skins.FirstOrDefault(skin => skin.Id.Equals(selectedSkinId, StringComparison.OrdinalIgnoreCase))
            ?? Skins.FirstOrDefault();
    }
}
