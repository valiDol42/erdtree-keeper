namespace ErdtreeKeeper.Core;

/// <summary>
/// Насколько глубоко программа понимает формат сейва.
///
/// От этого зависит ровно одно: что честно сказать игроку о проверке. Сообщить,
/// что сошлись контрольные суммы, там, где проверена только структура, - хуже,
/// чем не проверять вовсе.
/// </summary>
public enum SaveLayout
{
    /// <summary>Elden Ring: 10 слотов и профиль, у каждого своя MD5. Проверяется полностью.</summary>
    EldenRing,

    /// <summary>Контейнер BND4 (Dark Souls II и III, Sekiro, Armored Core VI, Nightreign): проверяется структура.</summary>
    Bnd4,

    /// <summary>Формат неизвестен: сверяется только точность копии по SHA-256.</summary>
    Opaque,
}

/// <summary>Откуда берётся корневая папка сохранений.</summary>
public enum SaveRootKind
{
    /// <summary>Подпапка %APPDATA%.</summary>
    AppData,

    /// <summary>Подпапка "Документы".</summary>
    Documents,

    /// <summary>Облачная папка Steam: userdata/&lt;аккаунт&gt;/&lt;appid&gt;/remote.</summary>
    SteamCloud,

    /// <summary>Папка, указанная человеком.</summary>
    Custom,

    /// <summary>Подпапка AppData\LocalLow в профиле Windows.</summary>
    LocalLow,

    /// <summary>Подпапка игры, установленной через Steam.</summary>
    SteamInstall,
}

/// <summary>
/// Одно из мест, где игра может держать сохранения.
///
/// Мест бывает несколько, и это не теория: Dark Souls Remastered кладёт сейв в
/// "Документы", а не в %APPDATA%, куда его поместили бы по аналогии с
/// остальными играми FromSoftware. Одного зашитого пути тут мало - программа
/// проверяет все известные и берёт тот, который нашёлся на этой машине.
/// </summary>
public sealed record SaveRoot(SaveRootKind Kind, string Path, string? SteamAppId = null)
{
    /// <summary>
    /// Путь на этом компьютере. Вычисляется, а не хранится: "Документы" могут
    /// быть перенесены на другой диск, и системная папка знает об этом, а
    /// зашитый путь - нет.
    /// </summary>
    public IEnumerable<string> Resolve(string? steamRoot = null) => Kind switch
    {
        SaveRootKind.AppData => [System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Path)],
        SaveRootKind.LocalLow => [ResolveIn(WindowsProfiles.Own)!],
        SaveRootKind.Documents => [System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), Path)],
        SaveRootKind.SteamInstall => SteamAppId is null
            ? []
            : SteamLibrary.FindInstallFolders(SteamAppId, steamRoot)
                .Select(folder => System.IO.Path.Combine(folder, Path)),
        _ => [Path],
    };

    /// <summary>
    /// То же место, но в чужом профиле Windows. Для своего профиля пути берутся
    /// у системы, а здесь собираются из стандартных имён: узнать, куда сосед
    /// перенёс свои "Документы", программа не может и не пытается.
    ///
    /// Для папки, указанной вручную, смысла в этом нет - такой путь абсолютный
    /// и к профилю не привязан.
    /// </summary>
    public string? ResolveIn(string profileFolder) => Kind switch
    {
        SaveRootKind.AppData => System.IO.Path.Combine(profileFolder, "AppData", "Roaming", Path),
        SaveRootKind.LocalLow => System.IO.Path.Combine(profileFolder, "AppData", "LocalLow", Path),
        SaveRootKind.Documents => System.IO.Path.Combine(profileFolder, "Documents", Path),
        _ => null,
    };
}

/// <summary>Публичная карта или трекер, связанный со встроенным профилем.</summary>
public sealed record GameTracker(string Title, string Url, string DescriptionKey)
{
    public string Host => new Uri(Url).Host;
}

/// <summary>
/// Игра, сохранения которой программа умеет копировать.
///
/// Всё, что раньше было зашито под Elden Ring - путь, расширения, имя процесса,
/// способ проверки, - собрано здесь. Добавить игру значит добавить запись, а не
/// править логику: на этом же механизме работают и игры, добавленные вручную.
/// </summary>
public sealed record GameProfile(
    string Id,
    string Name,
    SaveRootKind RootKind,
    string RootPath,
    IReadOnlyList<string> Extensions,
    string? PrimaryFile,
    IReadOnlyList<string> ProcessNames,
    SaveLayout Layout,
    bool BuiltIn = true)
{
    /// <summary>Игра, для которой программа знает карту и называет снимки местом.</summary>
    public bool HasMapKnowledge => Layout == SaveLayout.EldenRing;

    /// <summary>Расширение по умолчанию для имени снимка.</summary>
    public string DefaultExtension => Extensions.Count > 0 ? Extensions[0] : ".sav";

    /// <summary>
    /// Другие места, где эта игра встречается. Проверяются после основного.
    /// </summary>
    public IReadOnlyList<SaveRoot> AlternateRoots { get; init; } = [];

    public string? SteamAppId { get; init; }

    public GameTracker? Tracker { get; init; }

    /// <summary>Имена живых сейвов, когда одного расширения для поиска мало.</summary>
    public IReadOnlyList<string> SourceFileNames { get; init; } = [];

    public bool LooksLikeSourceSave(string fileName) => SourceFileNames.Count == 0
        ? LooksLikeSave(fileName)
        : SourceFileNames.Contains(fileName, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Все места, где стоит искать сохранения, в порядке проверки: сначала
    /// свой профиль Windows, затем остальные профили на этом компьютере.
    ///
    /// Профилей на машине бывает несколько - старый после переустановки,
    /// второй человек в семье, - и игру вполне могли запускать под другим.
    /// Искать только в своём означало бы отвечать "сохранений нет" там, где
    /// они есть.
    /// </summary>
    public IEnumerable<string> ResolveRoots()
    {
        foreach (var place in ResolveOwnRoots()) yield return place;

        foreach (var profile in WindowsProfiles.Others())
        {
            foreach (var place in Places())
            {
                var inProfile = place.ResolveIn(profile);
                if (inProfile is not null) yield return inProfile;
            }
        }
    }

    /// <summary>
    /// Только места в своём профиле. Их показывают человеку, когда сохранения
    /// не нашлись: полный список с чужими профилями занял бы десяток строк и
    /// ничего не объяснил.
    /// </summary>
    public IEnumerable<string> ResolveOwnRoots(string? steamRoot = null) =>
        Places().SelectMany(place => place.Resolve(steamRoot));

    private List<SaveRoot> Places()
    {
        var places = new List<SaveRoot>(AlternateRoots.Count + 1) { new(RootKind, RootPath, SteamAppId) };
        places.AddRange(AlternateRoots);
        return places;
    }

    /// <summary>
    /// Папка сохранений на этом компьютере: первая из известных, которая
    /// действительно существует. Если не нашлось ни одной - основная, чтобы
    /// человеку было что показать в сообщении.
    /// </summary>
    public string ResolveRoot()
    {
        string? first = null;

        foreach (var candidate in ResolveRoots())
        {
            first ??= candidate;

            try
            {
                if (Directory.Exists(candidate)) return candidate;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Недоступный диск - просто пробуем следующее место.
            }
        }

        return first ?? (RootKind == SaveRootKind.SteamInstall ? "" : RootPath);
    }

    /// <summary>Похож ли файл на сохранение этой игры.</summary>
    public bool LooksLikeSave(string fileName)
    {
        // Пустой список расширений - согласие на любой файл. Так добавляются
        // игры, о формате которых неизвестно ничего, а копировать надо.
        if (Extensions.Count == 0) return true;

        foreach (var ext in Extensions)
        {
            if (fileName.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) return true;

            // Резервные копии, которые делает сама игра.
            if (fileName.EndsWith(ext + ".bak", StringComparison.OrdinalIgnoreCase)) return true;
        }

        return false;
    }

    /// <summary>Расширение файла без учёта ".bak" - им называется снимок.</summary>
    public string ExtensionOf(string fileName)
    {
        foreach (var ext in Extensions)
        {
            if (fileName.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) return ext;
            if (fileName.EndsWith(ext + ".bak", StringComparison.OrdinalIgnoreCase)) return ext;
        }

        var actual = Path.GetExtension(fileName);
        return actual.Length > 0 ? actual : DefaultExtension;
    }
}

/// <summary>
/// Встроенный список игр.
///
/// Сейвы могут лежать прямо в папке игры или в подпапках отдельных аккаунтов.
/// Пути и имена файлов задаются отдельно для каждой игры.
/// </summary>
public static class GameProfiles
{
    public const string EldenRingId = "elden-ring";
    public const string EldenRingTrackerUrl = "https://eldenring.krut.top";

    public static GameTracker EldenRingTracker { get; } =
        new("Erdtree Compass", EldenRingTrackerUrl, "tracker.eldenRing");

    /// <summary>
    /// Игры, о которых программа знает без настройки.
    ///
    /// Пути отвечают тому, где эти игры на Windows держат сейвы. Если игра
    /// стоит не там, её всегда можно добавить вручную - поиск папки от этого
    /// списка не зависит.
    /// </summary>
    public static readonly IReadOnlyList<GameProfile> BuiltIn =
    [
        new(EldenRingId, "Elden Ring", SaveRootKind.AppData, "EldenRing",
            [".sl2", ".co2"], "ER0000.sl2",
            ["eldenring", "start_protected_game"], SaveLayout.EldenRing)
        {
            Tracker = EldenRingTracker,
        },

        new("nightreign", "Elden Ring Nightreign", SaveRootKind.AppData, "Nightreign",
            [".sl2", ".co2"], "NR0000.sl2",
            ["nightreign", "start_protected_game"], SaveLayout.Bnd4)
        {
            Tracker = new("Elden Ring Nightreign", "https://nr.krut.top/", "tracker.nightreign"),
        },

        // Проверено на машине с установленной игрой: сейв лежит в
        // "Документах", хотя остальные игры FromSoftware держат его в
        // %APPDATA%. Второй путь оставлен на случай другой сборки игры.
        new("dark-souls-remastered", "Dark Souls Remastered", SaveRootKind.Documents,
            Path.Combine("NBGI", "DARK SOULS REMASTERED"),
            [".sl2", ".sdt"], "DRAKS0005.sl2",
            ["DarkSoulsRemastered"], SaveLayout.Bnd4)
        {
            AlternateRoots =
            [
                new SaveRoot(SaveRootKind.AppData, Path.Combine("NBGI", "DARK SOULS REMASTERED")),
            ],
            Tracker = new("Dark Souls: Remastered", "https://darksouls.krut.top/?game=ds1", "tracker.darkSouls"),
        },

        new("dark-souls-ptde", "Dark Souls: Prepare to Die Edition", SaveRootKind.Documents,
            Path.Combine("NBGI", "DarkSouls"),
            [".sdt", ".sl2"], "DRAKS0005.sdt",
            ["DARKSOULS"], SaveLayout.Opaque)
        {
            AlternateRoots =
            [
                new SaveRoot(SaveRootKind.Documents, Path.Combine("NBGI", "DARK SOULS")),
                new SaveRoot(SaveRootKind.AppData, Path.Combine("NBGI", "DarkSouls")),
            ],
        },

        new("dark-souls-2", "Dark Souls II", SaveRootKind.AppData, "DarkSoulsII",
            [".sl2"], "DARKSII0000.sl2",
            ["DarkSoulsII"], SaveLayout.Bnd4)
        {
            AlternateRoots = [new SaveRoot(SaveRootKind.Documents, Path.Combine("NBGI", "DarkSoulsII"))],
            Tracker = new("Dark Souls II: Scholar of the First Sin", "https://darksouls.krut.top/?game=ds2", "tracker.darkSouls"),
        },

        new("dark-souls-3", "Dark Souls III", SaveRootKind.AppData, "DarkSoulsIII",
            [".sl2"], "DS30000.sl2",
            ["DarkSoulsIII"], SaveLayout.Bnd4)
        {
            AlternateRoots = [new SaveRoot(SaveRootKind.Documents, Path.Combine("NBGI", "DarkSoulsIII"))],
            Tracker = new("Dark Souls III", "https://darksouls.krut.top/?game=ds3", "tracker.darkSouls"),
        },

        new("sekiro", "Sekiro: Shadows Die Twice", SaveRootKind.AppData, "Sekiro",
            [".sl2"], "S0000.sl2",
            ["sekiro"], SaveLayout.Bnd4)
        {
            AlternateRoots = [new SaveRoot(SaveRootKind.Documents, Path.Combine("NBGI", "Sekiro"))],
        },

        new("armored-core-6", "Armored Core VI", SaveRootKind.AppData, "ArmoredCore6",
            [".sl2"], "AC60000.sl2",
            ["armoredcore6", "start_protected_game"], SaveLayout.Bnd4)
        {
            AlternateRoots = [new SaveRoot(SaveRootKind.Documents, Path.Combine("NBGI", "ArmoredCore6"))],
        },

        new("hollow-knight", "Hollow Knight", SaveRootKind.LocalLow, Path.Combine("Team Cherry", "Hollow Knight"),
            [".dat"], "user1.dat", ["hollow_knight"], SaveLayout.Opaque)
        {
            SourceFileNames = ["user1.dat", "user2.dat", "user3.dat", "user4.dat"],
            Tracker = new("Hollow Knight", "https://hk.krut.top/", "tracker.hollowKnight"),
        },

        new("phantom-blade-zero", "Phantom Blade Zero", SaveRootKind.SteamInstall,
            Path.Combine("ProjectPBZ", "Saved", "SaveGames", "Steam"),
            [".sav"], "PBZSaveGame.sav", ["PBZ"], SaveLayout.Opaque)
        {
            SteamAppId = "4115450",
            SourceFileNames = ["PBZSaveGame.sav"],
            Tracker = new("Phantom Blade Zero", "https://pbz.krut.top/", "tracker.phantomBladeZero"),
        },
    ];

    public static GameProfile EldenRing => BuiltIn[0];

    /// <summary>Профиль по идентификатору. Неизвестный - Elden Ring: с него всё начиналось.</summary>
    public static GameProfile ById(IEnumerable<GameProfile> all, string? id) =>
        all.FirstOrDefault(g => g.Id == id) ?? EldenRing;

    /// <summary>
    /// Игра, добавленная человеком, - в виде профиля.
    ///
    /// Идентификатор придумывается один раз и живёт в настройках: по нему
    /// привязаны папка снимков и последний выбранный файл.
    /// </summary>
    public static GameProfile FromCustom(CustomGame game) => new(
        string.IsNullOrWhiteSpace(game.Id) ? NewCustomId() : game.Id,
        string.IsNullOrWhiteSpace(game.Name) ? game.Id : game.Name,
        game.IsSteamCloud ? SaveRootKind.SteamCloud : SaveRootKind.Custom,
        game.Folder ?? "",
        SplitExtensions(game.Extensions),
        string.IsNullOrWhiteSpace(game.PrimaryFile) ? null : game.PrimaryFile,
        string.IsNullOrWhiteSpace(game.Process) ? [] : [game.Process!],
        SaveLayout.Opaque,
        BuiltIn: false);

    public static string NewCustomId() => "custom-" + Guid.NewGuid().ToString("N")[..8];

    /// <summary>
    /// Расширения из строки вида ".sav, .dat".
    ///
    /// Пустая строка означает "любой файл": для незнакомой игры это честнее,
    /// чем угадать расширение и показать пустой список.
    /// </summary>
    public static IReadOnlyList<string> SplitExtensions(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return [];

        return value
            .Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(part => part.StartsWith('.') ? part : "." + part)
            .Select(part => part.ToLowerInvariant())
            .Distinct()
            .ToList();
    }
}
