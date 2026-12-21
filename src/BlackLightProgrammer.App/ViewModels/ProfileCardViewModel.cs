using System.Globalization;
using BlackLightProgrammer.App.Services;
using BlackLightProgrammer.Core.Models;
using BlackLightProgrammer.Core.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BlackLightProgrammer.App.ViewModels;

public sealed record ProfileChangeDisplayRow(
    string Label,
    string DefaultValue,
    string ProfileValue);

public sealed partial class ProfileCardViewModel : ObservableObject
{
    private const int MaxPreviewChanges = 5;

    [ObservableProperty]
    private bool _isCompatibleWithReadDriver;

    [ObservableProperty]
    private bool _isActiveInEditor;

    [ObservableProperty]
    private bool _isDimmed;

    [ObservableProperty]
    private bool _canTransferSettings;

    public ProfileCardViewModel(LuminaireProfile profile)
    {
        Profile = profile ?? throw new ArgumentNullException(nameof(profile));
        RebuildChangeRows();
    }

    public LuminaireProfile Profile { get; }

    public string ProfileId => Profile.ProfileId;

    public string ProfileName => Profile.ProfileName;

    public string LuminaireFamily => Profile.LuminaireFamily;

    public string BrandId => Profile.DriverBinding.BrandId;

    public string BrandBadge => VendorFileExtensionRouter.FormatBrandBadge(BrandId);

    public string ModelId => Profile.DriverBinding.ModelId;

    public string ModelName => string.IsNullOrWhiteSpace(Profile.DriverBinding.ModelName)
        ? Profile.DriverBinding.ModelId
        : Profile.DriverBinding.ModelName;

    public bool HasDistinctModelId =>
        !string.Equals(ModelId, ModelName, StringComparison.OrdinalIgnoreCase);

    public string OutputCurrentText => Profile.ResolveOutputCurrentDisplay();

    public string MeasuredPowerText => Profile.MeasuredPowerW.HasValue
        ? $"{Profile.MeasuredPowerW.Value.ToString("G", CultureInfo.InvariantCulture)} W"
        : "—";

    public string TargetAndBoardText
    {
        get
        {
            var parts = new List<string>(2);
            if (!string.IsNullOrWhiteSpace(Profile.LedBoardSpec))
            {
                parts.Add(Profile.LedBoardSpec.Trim());
            }

            if (Profile.TargetPowerW.HasValue)
            {
                parts.Add($"{Profile.TargetPowerW.Value.ToString("G", CultureInfo.InvariantCulture)} W");
            }

            return parts.Count > 0 ? string.Join(" • ", parts) : "—";
        }
    }

    public string? Notes => Profile.Notes;

    public bool HasNotes => !string.IsNullOrWhiteSpace(Profile.Notes);

    public bool HasPartialProgramming => Profile.SelectedProgrammingFeatures is { Count: > 0 };

    public string PartialFeaturesText => HasPartialProgramming
        ? string.Join(", ", Profile.SelectedProgrammingFeatures!)
        : string.Empty;

    public IReadOnlyList<ProfileChangeDisplayRow> PreviewChanges { get; private set; } = Array.Empty<ProfileChangeDisplayRow>();

    public bool HasChanges => Profile.DefaultChangesSummary.Count > 0;

    public int RemainingChangesCount => Math.Max(0, Profile.DefaultChangesSummary.Count - MaxPreviewChanges);

    public bool HasMoreChanges => RemainingChangesCount > 0;

    public string ChangesHeaderText => HasChanges
        ? AppStrings.Format("Str_ProfileChangesHeaderFormat", Profile.DefaultChangesSummary.Count)
        : AppStrings.Get("Str_ProfileNoChanges");

    public string MoreChangesText => HasMoreChanges
        ? AppStrings.Format("Str_ProfileMoreChangesFormat", RemainingChangesCount)
        : string.Empty;

    public string UpdatedDateText => Profile.UpdatedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    public void UpdateLiveContext(
        string? liveBrandId,
        string? liveModelId,
        string? activeProfileId)
    {
        var hasLive = !string.IsNullOrWhiteSpace(liveBrandId) && !string.IsNullOrWhiteSpace(liveModelId);
        var sameBrand = hasLive && string.Equals(BrandId, liveBrandId, StringComparison.OrdinalIgnoreCase);
        var sameModel = sameBrand && string.Equals(ModelId, liveModelId, StringComparison.OrdinalIgnoreCase);

        IsCompatibleWithReadDriver = sameModel;
        IsDimmed = hasLive && !sameModel;
        CanTransferSettings = sameBrand && !sameModel;
        IsActiveInEditor = !string.IsNullOrWhiteSpace(activeProfileId) &&
                           string.Equals(ProfileId, activeProfileId, StringComparison.OrdinalIgnoreCase);
    }

    public bool MatchesSearch(string query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return true;
        }

        var q = query.Trim();
        if (ProfileName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            LuminaireFamily.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            BrandId.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            BrandBadge.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            ModelId.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            ModelName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            OutputCurrentText.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            MeasuredPowerText.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            TargetAndBoardText.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            (!string.IsNullOrWhiteSpace(Notes) && Notes.Contains(q, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        foreach (var change in Profile.DefaultChangesSummary)
        {
            var localizedLabel = LocalizationService.TranslateParameterLabel(change.Key, change.Label);
            if (localizedLabel.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                change.Label.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                change.DefaultValue.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                change.ProfileValue.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public void RefreshLocalization()
    {
        RebuildChangeRows();
        OnPropertyChanged(nameof(PreviewChanges));
        OnPropertyChanged(nameof(ChangesHeaderText));
        OnPropertyChanged(nameof(MoreChangesText));
    }

    private void RebuildChangeRows()
    {
        PreviewChanges = Profile.DefaultChangesSummary
            .Take(MaxPreviewChanges)
            .Select(c => new ProfileChangeDisplayRow(
                LocalizationService.TranslateParameterLabel(c.Key, c.Label),
                c.DefaultValue,
                c.ProfileValue))
            .ToArray();
    }
}

public sealed partial class SaveProfileDialogViewModel : ObservableObject
{
    private bool _userEditedName;

    [ObservableProperty]
    private string _luminaireFamily = string.Empty;

    [ObservableProperty]
    private string _targetPowerText = string.Empty;

    [ObservableProperty]
    private string _measuredPowerText = string.Empty;

    [ObservableProperty]
    private string _ledBoardSpec = string.Empty;

    [ObservableProperty]
    private string _profileName = string.Empty;

    [ObservableProperty]
    private string _notes = string.Empty;

    [ObservableProperty]
    private string _validationError = string.Empty;

    public SaveProfileDialogViewModel(
        DriverSchema schema,
        string outputCurrentDisplay,
        int defaultChangesCount,
        LuminaireProfile? seedProfile = null)
    {
        ArgumentNullException.ThrowIfNull(schema);

        BrandId = schema.BrandId;
        BrandBadge = VendorFileExtensionRouter.FormatBrandBadge(schema.BrandId);
        ModelId = schema.ModelId;
        ModelName = string.IsNullOrWhiteSpace(schema.ModelName) ? schema.ModelId : schema.ModelName;
        OutputCurrentDisplay = string.IsNullOrWhiteSpace(outputCurrentDisplay) ? "—" : outputCurrentDisplay;
        DefaultChangesCount = defaultChangesCount;

        if (seedProfile is not null)
        {
            _luminaireFamily = seedProfile.LuminaireFamily;
            _targetPowerText = seedProfile.TargetPowerW?.ToString("G", CultureInfo.InvariantCulture) ?? string.Empty;
            _measuredPowerText = seedProfile.MeasuredPowerW?.ToString("G", CultureInfo.InvariantCulture) ?? string.Empty;
            _ledBoardSpec = seedProfile.LedBoardSpec ?? string.Empty;
            _profileName = seedProfile.ProfileName;
            _notes = seedProfile.Notes ?? string.Empty;
            _userEditedName = !string.IsNullOrWhiteSpace(_profileName);
        }
        else
        {
            _profileName = ModelName;
        }
    }

    public string BrandId { get; }

    public string BrandBadge { get; }

    public string ModelId { get; }

    public string ModelName { get; }

    public string OutputCurrentDisplay { get; }

    public int DefaultChangesCount { get; }

    public bool HasValidationError => !string.IsNullOrWhiteSpace(ValidationError);

    public string DriverBindingSummary => $"{BrandBadge} • {ModelName} ({OutputCurrentDisplay})";

    partial void OnValidationErrorChanged(string value) => OnPropertyChanged(nameof(HasValidationError));

    partial void OnLuminaireFamilyChanged(string value) => UpdateAutoSuggestedName();

    partial void OnTargetPowerTextChanged(string value) => UpdateAutoSuggestedName();

    partial void OnLedBoardSpecChanged(string value) => UpdateAutoSuggestedName();

    public void MarkProfileNameManuallyEdited() => _userEditedName = true;

    public bool TryBuildMetadata(
        out string profileName,
        out string luminaireFamily,
        out double? targetPowerW,
        out double? measuredPowerW,
        out string? ledBoardSpec,
        out string? notes)
    {
        profileName = ProfileName.Trim();
        luminaireFamily = LuminaireFamily.Trim();
        ledBoardSpec = string.IsNullOrWhiteSpace(LedBoardSpec) ? null : LedBoardSpec.Trim();
        notes = string.IsNullOrWhiteSpace(Notes) ? null : Notes.Trim();
        targetPowerW = null;
        measuredPowerW = null;

        if (string.IsNullOrWhiteSpace(profileName))
        {
            ValidationError = AppStrings.Get("Str_ProfileDialogValidationNameRequired");
            return false;
        }

        if (!TryParseOptionalPositiveDouble(TargetPowerText, out targetPowerW) ||
            !TryParseOptionalPositiveDouble(MeasuredPowerText, out measuredPowerW))
        {
            ValidationError = AppStrings.Get("Str_ProfileDialogValidationPowerInvalid");
            return false;
        }

        ValidationError = string.Empty;
        return true;
    }

    private void UpdateAutoSuggestedName()
    {
        if (_userEditedName)
        {
            return;
        }

        var parts = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(LuminaireFamily))
        {
            parts.Add(LuminaireFamily.Trim());
        }

        if (TryParseOptionalPositiveDouble(TargetPowerText, out var power) && power.HasValue)
        {
            parts.Add($"{power.Value.ToString("G", CultureInfo.InvariantCulture)}W");
        }

        var primary = string.Join(" ", parts);
        var board = LedBoardSpec.Trim();
        if (!string.IsNullOrWhiteSpace(primary) && !string.IsNullOrWhiteSpace(board))
        {
            ProfileName = $"{primary} • {board}";
        }
        else if (!string.IsNullOrWhiteSpace(primary))
        {
            ProfileName = primary;
        }
        else if (!string.IsNullOrWhiteSpace(board))
        {
            ProfileName = $"{ModelName} • {board}";
        }
        else
        {
            ProfileName = ModelName;
        }
    }

    private static bool TryParseOptionalPositiveDouble(string? raw, out double? parsed)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            parsed = null;
            return true;
        }

        var normalized = raw.Trim().Replace(',', '.');
        if (double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out var val) &&
            double.IsFinite(val) &&
            val > 0)
        {
            parsed = val;
            return true;
        }

        parsed = null;
        return false;
    }
}
