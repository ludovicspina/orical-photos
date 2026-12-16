using Microsoft.Windows.ApplicationModel.Resources;

namespace OricalPhotos.App.Localization;

/// <summary>
/// Chaînes de code. Les fichiers .resw restent la source traduite ;
/// le dictionnaire français sert de repli si le PRI n'est pas encore chargé.
/// </summary>
public static class Strings
{
    private static readonly Dictionary<string, string> French = new(StringComparer.Ordinal)
    {
        ["AllPhotos"] = "Toute la bibliothèque",
        ["AllAlbums"] = "Tous les albums",
        ["StageDiscover"] = "Découverte",
        ["StageAnalyze"] = "Analyse",
        ["StageFinalize"] = "Finalisation",
        ["StageDone"] = "Terminé",
        ["IndexCancelled"] = "Indexation annulée",
        ["Ready"] = "Prêt",
        ["MultipleSelection"] = "éléments sélectionnés",
        ["Trash"] = "Corbeille",
        ["SortTakenDesc"] = "Date, plus récentes",
        ["SortTakenAsc"] = "Date, plus anciennes",
        ["SortNameAsc"] = "Nom (A-Z)",
        ["SortNameDesc"] = "Nom (Z-A)",
        ["SortSizeDesc"] = "Taille, plus grandes",
        ["SortSizeAsc"] = "Taille, plus petites",
        ["RestartLanguage"] = "Redémarrez l'application pour appliquer la langue.",
        ["SettingsSaved"] = "Paramètres enregistrés.",
        ["NoBackupFolder"] = "Choisissez un dossier de sauvegarde.",
        ["BackupDone"] = "Sauvegarde terminée.",
        ["DuplicatesReady"] = "Groupes de doublons à jour."
    };

    private static ResourceLoader? _loader;

    public static string Get(string key)
    {
        try
        {
            _loader ??= new ResourceLoader();
            var value = _loader.GetString(key);
            if (!string.IsNullOrEmpty(value))
                return value;
        }
        catch (Exception)
        {
            _loader = null;
        }

        return French.TryGetValue(key, out var fallback) ? fallback : key;
    }
}
