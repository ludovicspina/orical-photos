<p align="center">
  <img src="src/OricalPhotos.App/Assets/Logo.png" width="96" alt="Orical Photos">
</p>

# Orical Photos

Application Windows pour ranger, parcourir et sauvegarder une photothèque. Ce n'est pas un logiciel de retouche. Le socle est gratuit. Les contrats dans `OricalPhotos.Core` laissent la place à des extensions ultérieures, sans les embarquer.

## Installer

L'installateur n'est pas versionné (binaire volumineux). Pour le produire :

```powershell
dotnet publish src/OricalPhotos.App/OricalPhotos.App.csproj -c Release -p:Platform=x64 -r win-x64 --self-contained true -o installer/stage
& "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe" installer/OricalPhotos.iss
```

Le fichier `OricalPhotos-Setup.exe` apparaît à la racine. Il installe l'application dans `C:\Program Files\Orical Photos`, ajoute un raccourci au menu Démarrer, et s'inscrit dans les applications Windows. Inno Setup 6 est nécessaire pour cette étape.

La désinstallation retire le programme. Les photos, l'index et les réglages restent dans `%LocalAppData%\OricalPhotos`.

## Fonctions

- Grille qui remplit la largeur, liste, dossiers à gauche
- Albums créés à la main, albums par année et par appareil
- Visionneuse (double-clic), diaporama, comparaison de deux ou trois photos, impression
- Indexation en arrière-plan, avec une barre de progression
- EXIF : date, appareil, objectif, exposition
- RAW (CR2, CR3, NEF, ARW, DNG et formats proches) via l'aperçu JPEG embarqué
- Légende, recopiée dans un fichier `.xmp` à côté de la photo
- File « À corriger » : date de prise de vue absente, fichier illisible ou vignette manquante
- Recherche par nom et par appareil
- Import depuis un téléphone, une carte ou un dossier : copie dans `Telephone`, puis suppression sur l'appareil si la copie a la même taille
- Sauvegarde liée à un dossier sur un disque, reconnu par le numéro de série du volume même si la lettre change
- Ouvrir une sauvegarde, et réimporter uniquement les photos absentes de la bibliothèque
- Suppression protégée : le fichier part dans une corbeille locale et peut être restauré
- Thème sombre, français par défaut, anglais dans les paramètres

## Stack

| Rôle | Choix |
| --- | --- |
| Runtime | .NET 9, C# 13 |
| Interface | WinUI 3, Windows App SDK 2.7, unpackagée et autonome |
| MVVM | CommunityToolkit.Mvvm |
| Index | SQLite (`Microsoft.Data.Sqlite`), mode WAL |
| Pixels | Windows Imaging Component (WIC) |
| EXIF | MetadataExtractor |
| Journaux | Serilog |
| Composition | Microsoft.Extensions.DependencyInjection |
| Installateur | Inno Setup 6 |

Les vignettes et l'orientation EXIF passent par WIC. Il n'y a pas de bibliothèque d'image tierce. HEIC et AVIF n'ont une vignette que si un codec WIC est installé.

## Prérequis

- Windows 10 1809 (build 17763) ou plus récent, 64 bits
- SDK .NET 9 (`global.json` demande 9.0.x)

```powershell
dotnet --list-sdks
```

## Compiler et lancer

Depuis la racine :

```powershell
dotnet build OricalPhotos.sln
dotnet test OricalPhotos.sln
dotnet run --project src/OricalPhotos.App
```

La première compilation télécharge le Windows App SDK et peut prendre plusieurs minutes.

Au premier lancement, la bibliothèque pointe vers le dossier Images. **Indexer** parcourt ce dossier. Les données restent dans `%LocalAppData%\OricalPhotos` :

| Fichier | Rôle |
| --- | --- |
| `library.db` | Index SQLite |
| `thumbs/` | Vignettes |
| `recycle/` | Copies des suppressions protégées |
| `settings.json` | Préférences |
| `logs/orical-*.log` | Journal quotidien |

Pour l'anglais : Paramètres, langue `en-US`, puis redémarrage.

## Architecture

```text
OricalPhotos.sln
src/OricalPhotos.App            WinUI 3, vues, view models
src/OricalPhotos.Core           Modèles, contrats, règles sans I/O
src/OricalPhotos.Infrastructure SQLite, fichiers, EXIF, vignettes, sauvegarde
tests/OricalPhotos.Tests        xUnit
installer/OricalPhotos.iss      Script Inno Setup
```

`App` dépend de `Core` et `Infrastructure`. `Infrastructure` dépend de `Core`. Les tests ne référencent pas WinUI.

L'indexation énumère les fichiers, les analyse en parallèle (hash, EXIF, vignette), puis écrit par lots dans SQLite. Un fichier déjà indexé, de même taille et de même seconde de modification, n'est pas relu. Un fichier absent du disque est marqué supprimé dans l'index. Une erreur de lecture n'arrête pas le parcours.

La grille charge des pages de 80 fiches. La sauvegarde copie vers le dossier lié au disque. La réimportation recopie une photo seulement si le même chemin relatif n'existe pas déjà avec la même taille.

## Extensions

Enregistrer une implémentation dans le conteneur d'injection :

- `IAnalysisPlugin` — annotations pendant l'indexation
- `IEmbeddingProvider` — vecteur stocké dans `photo_embeddings`
- `IBackupDestination` — autre cible que la copie locale

Aucun module payant n'est chargé.

## Limites

- Le diaporama décode à 3840 px. Zoomer au-delà adoucit l'image.
- HEIC et AVIF sont indexés si les métadonnées sont lisibles. La vignette dépend du codec installé.
- Le RAW affiche l'aperçu JPEG du boîtier, pas un dématriçage du capteur.
- Une photo sans date EXIF entre dans « À corriger ». Le tri utilise alors la date du fichier.
- Les vidéos copiées depuis un téléphone sont déposées sur le disque, mais ne sont pas indexées.
- Un changement de fichier dans la même seconde, à taille égale, attend le prochain passage forcé.
