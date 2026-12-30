using System.Collections.ObjectModel;
using System.Globalization;
using BlackLightProgrammer.App.Services;
using BlackLightProgrammer.Core.Models;
using BlackLightProgrammer.Core.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BlackLightProgrammer.App.ViewModels;

public sealed partial class ProfileKelvinFilterOption : ObservableObject
{
    private readonly Action<int?>? _onSelected;

    [ObservableProperty]
    private bool _isSelected;

    public ProfileKelvinFilterOption(
        int? kelvinValue,
        string displayName,
        bool isSelected = false,
        Action<int?>? onSelected = null)
    {
        KelvinValue = kelvinValue;
        DisplayName = displayName;
        _isSelected = isSelected;
        _onSelected = onSelected;
    }

    public int? KelvinValue { get; }

    public string DisplayName { get; }

    partial void OnIsSelectedChanged(bool value)
    {
        if (value)
        {
            _onSelected?.Invoke(KelvinValue);
        }
    }
}

public enum ProfileFamilyOptionKind
{
    None,
    Existing,
    Custom
}

public sealed record ProfileFamilyOption(
    ProfileFamilyOptionKind Kind,
    string Value,
    string DisplayName)
{
    public override string ToString() => DisplayName;
}

public enum ProfileCategoryNodeKind
{
    All,
    Family,
    Variant,
    Uncategorized
}

public sealed partial class ProfileCategoryNodeViewModel : ObservableObject
{
    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    private bool _isExpanded = true;

    public ProfileCategoryNodeViewModel(
        ProfileCategoryNodeKind nodeKind,
        string displayName,
        string? familyKey = null,
        string? variantKey = null,
        int totalCount = 0,
        int compatibleCount = 0)
    {
        NodeKind = nodeKind;
        DisplayName = displayName;
        FamilyKey = familyKey;
        VariantKey = variantKey;
        TotalCount = totalCount;
        CompatibleCount = compatibleCount;
    }

    public ProfileCategoryNodeKind NodeKind { get; }

    public string DisplayName { get; }

    public string? FamilyKey { get; }

    public string? VariantKey { get; }

    public int TotalCount { get; }

    public int CompatibleCount { get; }

    public bool HasCompatible => CompatibleCount > 0;

    public string CompatibleBadgeText => $"{CompatibleCount} ✓";

    public ObservableCollection<ProfileCategoryNodeViewModel> Children { get; } = new();

    public bool HasChildren => Children.Count > 0;

    public bool IsVariantNode => NodeKind == ProfileCategoryNodeKind.Variant;
}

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

    public string ResolvedFamily => Profile.ResolveFamilyAndVariant().Family;

    public string? ResolvedVariant => Profile.ResolveFamilyAndVariant().Variant;

    public string FamilyVariantLabel => LuminaireProfile.FormatFamilyVariantDisplay(ResolvedFamily, ResolvedVariant);

    public bool HasFamilyVariant => !string.IsNullOrWhiteSpace(FamilyVariantLabel);

    public string BrandId => Profile.DriverBinding.BrandId;

    public string BrandBadge => VendorFileExtensionRouter.FormatBrandBadge(BrandId);

    public string ModelId => Profile.DriverBinding.ModelId;

    public string ModelName => string.IsNullOrWhiteSpace(Profile.DriverBinding.ModelName)
        ? Profile.DriverBinding.ModelId
        : Profile.DriverBinding.ModelName;

    public bool HasDistinctModelId =>
        !string.Equals(ModelId, ModelName, StringComparison.OrdinalIgnoreCase);

    public string OutputCurrentText => Profile.ResolveOutputCurrentDisplay();

    public int? ColorTemperatureK => Profile.ColorTemperatureK;

    public bool HasColorTemperature => Profile.ColorTemperatureK.HasValue;

    public string ColorTemperatureText => Profile.ColorTemperatureK.HasValue
        ? $"{Profile.ColorTemperatureK.Value.ToString(CultureInfo.InvariantCulture)}K"
        : string.Empty;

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
        ? string.Join(", ", Profile.SelectedProgrammingFeatures!.Select(LocalizationService.TranslateFeatureCode))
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
            ResolvedFamily.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            (!string.IsNullOrWhiteSpace(ResolvedVariant) && ResolvedVariant.Contains(q, StringComparison.OrdinalIgnoreCase)) ||
            FamilyVariantLabel.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            BrandId.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            BrandBadge.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            ModelId.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            ModelName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            OutputCurrentText.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            MeasuredPowerText.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            TargetAndBoardText.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            (HasColorTemperature &&
             (ColorTemperatureText.Contains(q, StringComparison.OrdinalIgnoreCase) ||
              ColorTemperatureK!.Value.ToString(CultureInfo.InvariantCulture).Contains(q, StringComparison.OrdinalIgnoreCase))) ||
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
        OnPropertyChanged(nameof(PartialFeaturesText));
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
    private bool _syncingFamily;

    [ObservableProperty]
    private string _luminaireFamily = string.Empty;

    [ObservableProperty]
    private ProfileFamilyOption? _selectedFamilyOption;

    [ObservableProperty]
    private string _customLuminaireFamily = string.Empty;

    [ObservableProperty]
    private string _luminaireVariant = string.Empty;

    [ObservableProperty]
    private string _targetPowerText = string.Empty;

    [ObservableProperty]
    private string _measuredPowerText = string.Empty;

    [ObservableProperty]
    private string _ledBoardSpec = string.Empty;

    [ObservableProperty]
    private string _colorTemperatureText = string.Empty;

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
        LuminaireProfile? seedProfile = null,
        IEnumerable<string>? existingFamilies = null,
        double? prefillTargetPowerW = null,
        double? prefillMeasuredPowerW = null)
    {
        ArgumentNullException.ThrowIfNull(schema);

        BrandId = schema.BrandId;
        BrandBadge = VendorFileExtensionRouter.FormatBrandBadge(schema.BrandId);
        ModelId = schema.ModelId;
        ModelName = string.IsNullOrWhiteSpace(schema.ModelName) ? schema.ModelId : schema.ModelName;
        OutputCurrentDisplay = string.IsNullOrWhiteSpace(outputCurrentDisplay) ? "—" : outputCurrentDisplay;
        DefaultChangesCount = defaultChangesCount;
        ExistingFamilies = (existingFamilies ?? Array.Empty<string>())
            .Where(f => !string.IsNullOrWhiteSpace(f))
            .Select(f => f.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var noneOption = new ProfileFamilyOption(
            ProfileFamilyOptionKind.None,
            string.Empty,
            AppStrings.Get("Str_ProfileDialogFamilyNone"));
        var otherOption = new ProfileFamilyOption(
            ProfileFamilyOptionKind.Custom,
            string.Empty,
            AppStrings.Get("Str_ProfileDialogFamilyOther"));

        var options = new List<ProfileFamilyOption>(ExistingFamilies.Count + 2);
        if (ExistingFamilies.Count > 0)
        {
            options.Add(noneOption);
            foreach (var fam in ExistingFamilies)
            {
                options.Add(new ProfileFamilyOption(ProfileFamilyOptionKind.Existing, fam, fam));
            }

            options.Add(otherOption);
        }
        else
        {
            options.Add(otherOption);
            options.Add(noneOption);
        }

        FamilyOptions = options;

        if (seedProfile is not null)
        {
            var (resolvedFamily, resolvedVariant) = seedProfile.ResolveFamilyAndVariant();
            _luminaireFamily = resolvedFamily;
            _luminaireVariant = resolvedVariant ?? string.Empty;
            _targetPowerText = seedProfile.TargetPowerW?.ToString("G", CultureInfo.InvariantCulture) ?? string.Empty;
            _measuredPowerText = seedProfile.MeasuredPowerW?.ToString("G", CultureInfo.InvariantCulture) ?? string.Empty;
            _ledBoardSpec = seedProfile.LedBoardSpec ?? string.Empty;
            _colorTemperatureText = seedProfile.ColorTemperatureK?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
            _profileName = seedProfile.ProfileName;
            _notes = seedProfile.Notes ?? string.Empty;

            if (string.IsNullOrWhiteSpace(_luminaireFamily))
            {
                _selectedFamilyOption = noneOption;
            }
            else if (options.FirstOrDefault(o =>
                         o.Kind == ProfileFamilyOptionKind.Existing &&
                         string.Equals(o.Value, _luminaireFamily, StringComparison.OrdinalIgnoreCase)) is { } existingMatch)
            {
                _luminaireFamily = existingMatch.Value;
                _selectedFamilyOption = existingMatch;
            }
            else
            {
                _selectedFamilyOption = otherOption;
                _customLuminaireFamily = _luminaireFamily;
            }

            var expectedAutoName = BuildAutoSuggestedName();
            _userEditedName = !string.IsNullOrWhiteSpace(_profileName) &&
                              !string.Equals(_profileName.Trim(), expectedAutoName, StringComparison.OrdinalIgnoreCase);

            if (prefillTargetPowerW is double twSeed && double.IsFinite(twSeed) && twSeed > 0)
            {
                _targetPowerText = twSeed.ToString("G", CultureInfo.InvariantCulture);
            }

            if (prefillMeasuredPowerW is double mwSeed && double.IsFinite(mwSeed) && mwSeed > 0)
            {
                _measuredPowerText = mwSeed.ToString("G", CultureInfo.InvariantCulture);
            }
        }
        else
        {
            _selectedFamilyOption = ExistingFamilies.Count > 0 ? noneOption : otherOption;
            if (prefillTargetPowerW is double twNew && double.IsFinite(twNew) && twNew > 0)
            {
                _targetPowerText = twNew.ToString("G", CultureInfo.InvariantCulture);
            }

            if (prefillMeasuredPowerW is double mwNew && double.IsFinite(mwNew) && mwNew > 0)
            {
                _measuredPowerText = mwNew.ToString("G", CultureInfo.InvariantCulture);
            }

            _profileName = !string.IsNullOrWhiteSpace(_targetPowerText)
                ? BuildAutoSuggestedName()
                : ModelName;
        }
    }

    public IReadOnlyList<string> ExistingFamilies { get; }

    public IReadOnlyList<ProfileFamilyOption> FamilyOptions { get; }

    public bool IsCustomFamilySelected => SelectedFamilyOption?.Kind == ProfileFamilyOptionKind.Custom;

    public string BrandId { get; }

    public string BrandBadge { get; }

    public string ModelId { get; }

    public string ModelName { get; }

    public string OutputCurrentDisplay { get; }

    public int DefaultChangesCount { get; }

    public bool HasValidationError => !string.IsNullOrWhiteSpace(ValidationError);

    public string DriverBindingSummary => $"{BrandBadge} • {ModelName} ({OutputCurrentDisplay})";

    partial void OnValidationErrorChanged(string value) => OnPropertyChanged(nameof(HasValidationError));

    partial void OnSelectedFamilyOptionChanged(ProfileFamilyOption? value)
    {
        OnPropertyChanged(nameof(IsCustomFamilySelected));
        if (_syncingFamily || value is null)
        {
            return;
        }

        _syncingFamily = true;
        try
        {
            LuminaireFamily = value.Kind switch
            {
                ProfileFamilyOptionKind.Existing => value.Value,
                ProfileFamilyOptionKind.Custom => CustomLuminaireFamily,
                _ => string.Empty
            };
        }
        finally
        {
            _syncingFamily = false;
        }
    }

    partial void OnCustomLuminaireFamilyChanged(string value)
    {
        if (_syncingFamily || !IsCustomFamilySelected)
        {
            return;
        }

        _syncingFamily = true;
        try
        {
            LuminaireFamily = value;
        }
        finally
        {
            _syncingFamily = false;
        }
    }

    partial void OnLuminaireFamilyChanged(string value)
    {
        UpdateAutoSuggestedName();
        if (_syncingFamily)
        {
            return;
        }

        _syncingFamily = true;
        try
        {
            var trimmed = (value ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                SelectedFamilyOption = FamilyOptions.FirstOrDefault(o => o.Kind == ProfileFamilyOptionKind.None);
            }
            else if (FamilyOptions.FirstOrDefault(o =>
                         o.Kind == ProfileFamilyOptionKind.Existing &&
                         string.Equals(o.Value, trimmed, StringComparison.OrdinalIgnoreCase)) is { } match)
            {
                SelectedFamilyOption = match;
            }
            else
            {
                SelectedFamilyOption = FamilyOptions.FirstOrDefault(o => o.Kind == ProfileFamilyOptionKind.Custom);
                CustomLuminaireFamily = value ?? string.Empty;
            }
        }
        finally
        {
            _syncingFamily = false;
        }
    }

    partial void OnLuminaireVariantChanged(string value) => UpdateAutoSuggestedName();

    partial void OnTargetPowerTextChanged(string value) => UpdateAutoSuggestedName();

    partial void OnLedBoardSpecChanged(string value) => UpdateAutoSuggestedName();

    partial void OnColorTemperatureTextChanged(string value) => UpdateAutoSuggestedName();

    public void SetVariantPreset(string? variant) =>
        LuminaireVariant = variant ?? string.Empty;

    public void SetColorTemperaturePreset(int kelvin) =>
        ColorTemperatureText = kelvin.ToString(CultureInfo.InvariantCulture);

    public void MarkProfileNameManuallyEdited() => _userEditedName = true;

    public bool TryBuildMetadata(
        out string profileName,
        out string luminaireFamily,
        out string? luminaireVariant,
        out double? targetPowerW,
        out double? measuredPowerW,
        out string? ledBoardSpec,
        out int? colorTemperatureK,
        out string? notes)
    {
        profileName = ProfileName.Trim();
        (luminaireFamily, luminaireVariant) = LuminaireProfile.SplitFamilyAndVariant(LuminaireFamily, LuminaireVariant);
        if (!string.IsNullOrWhiteSpace(luminaireFamily))
        {
            var candidateFamily = luminaireFamily;
            var canonicalMatch = ExistingFamilies.FirstOrDefault(f =>
                string.Equals(f, candidateFamily, StringComparison.OrdinalIgnoreCase));
            if (canonicalMatch is not null)
            {
                luminaireFamily = canonicalMatch;
            }
        }
        ledBoardSpec = string.IsNullOrWhiteSpace(LedBoardSpec) ? null : LedBoardSpec.Trim();
        notes = string.IsNullOrWhiteSpace(Notes) ? null : Notes.Trim();
        targetPowerW = null;
        measuredPowerW = null;
        colorTemperatureK = null;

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

        if (!TryParseOptionalColorTemperatureK(ColorTemperatureText, out colorTemperatureK))
        {
            ValidationError = AppStrings.Get("Str_ProfileDialogValidationKelvinInvalid");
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

        ProfileName = BuildAutoSuggestedName();
    }

    private string BuildAutoSuggestedName()
    {
        var (family, variant) = LuminaireProfile.SplitFamilyAndVariant(LuminaireFamily, LuminaireVariant);
        var familyDisplay = LuminaireProfile.FormatFamilyVariantDisplay(family, variant);

        var parts = new List<string>(2);
        if (!string.IsNullOrWhiteSpace(familyDisplay))
        {
            parts.Add(familyDisplay);
        }

        if (TryParseOptionalPositiveDouble(TargetPowerText, out var power) && power.HasValue)
        {
            parts.Add($"{power.Value.ToString("G", CultureInfo.InvariantCulture)}W");
        }

        var primary = string.Join(" ", parts);
        var kelvin = TryParseOptionalColorTemperatureK(ColorTemperatureText, out var parsedKelvin) && parsedKelvin.HasValue
            ? $"{parsedKelvin.Value.ToString(CultureInfo.InvariantCulture)}K"
            : string.Empty;
        var board = LedBoardSpec.Trim();

        var segments = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(primary))
        {
            segments.Add(primary);
        }
        else if (!string.IsNullOrWhiteSpace(kelvin) || !string.IsNullOrWhiteSpace(board))
        {
            segments.Add(ModelName);
        }

        if (!string.IsNullOrWhiteSpace(kelvin))
        {
            segments.Add(kelvin);
        }

        if (!string.IsNullOrWhiteSpace(board))
        {
            segments.Add(board);
        }

        return segments.Count > 0 ? string.Join(" • ", segments) : ModelName;
    }

    public static bool TryParseOptionalColorTemperatureK(string? raw, out int? parsed)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            parsed = null;
            return true;
        }

        var normalized = raw.Trim();
        if (normalized.EndsWith('K') || normalized.EndsWith('k'))
        {
            normalized = normalized[..^1].Trim();
        }

        if (int.TryParse(normalized, NumberStyles.Integer, CultureInfo.InvariantCulture, out var val) &&
            val is >= 1000 and <= 20000)
        {
            parsed = val;
            return true;
        }

        parsed = null;
        return false;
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
