# Snapix

Outil de capture d'écran pour Windows 10/11, inspiré du flux de travail de ShareX :
**Impr. écran → sélection de zone → éditeur d'annotations → Entrée = copié dans le presse-papier.**

## Fonctionnalités

**Capture**
- `Impr. écran` : l'écran se fige (tous les écrans), sélection de zone à la souris
- Loupe au pixel près, coordonnées et couleur sous le curseur, flèches du clavier pour affiner
- Un simple clic capture la fenêtre (ou l'écran) survolée
- `Maj + Impr. écran` : écran actif · `Ctrl + Impr. écran` : refaire la dernière zone
- Multi-écrans et mise à l'échelle (125 %, 150 %…) gérés en pixels physiques

**Éditeur**
| Outil | Touche | | Outil | Touche |
|---|---|---|---|---|
| Sélection / déplacer | V | | Texte (contour, fond, simple) | T |
| Rectangle (plein ou non) | R | | Bulle de texte | B |
| Ellipse | E | | Étapes numérotées 1, 2, 3… | N |
| Flèche | A | | Flou | U |
| Ligne | L | | Pixelisation | P |
| Crayon | F | | Recadrer | C |
| Surligneur | H | | Pipette | I |
| Autocollants / smileys | K | | Extraire le texte (OCR) → presse-papier | O |

- Chaque forme reste modifiable : déplacer, redimensionner (poignées), changer couleur / épaisseur / taille
- `Maj` pendant le tracé : carré, cercle, angles de 45°
- `Entrée` copier et fermer · `Ctrl+C` copier · `Ctrl+S` enregistrer · `Ctrl+Z` / `Ctrl+Y` annuler / rétablir
- `Suppr` supprimer la forme · flèches pour la déplacer · `Ctrl + molette` zoom · `Échap` fermer

**Historique**
- Panneau de miniatures dans l'éditeur : un clic rouvre une capture **avec ses annotations encore modifiables**
- Clic droit sur l'icône de la zone de notification → *Captures récentes* (10 dernières) et *Historique complet*
- Stocké dans `%LOCALAPPDATA%\Snapix\History`, nettoyage automatique (300 captures par défaut)

**Système**
- Démarre avec Windows (réglable), une seule instance, interface en français
- Raccourcis configurables, prend la main sur `Impr. écran` à la place de l'Outil Capture de Windows 11

## Installation

Téléchargez `Snapix-Setup-x.y.z.exe` depuis les *Releases* (ou les artefacts du workflow *Build*) et lancez-le.
Aucun droit administrateur n'est nécessaire et .NET n'a pas besoin d'être installé.

L'installateur n'est pas signé : Windows SmartScreen peut afficher « Windows a protégé votre ordinateur ».
Cliquez sur **Informations complémentaires** puis **Exécuter quand même**.

## Développement

- C# / .NET 10 (WPF + WinForms pour l'overlay de sélection et l'icône de notification)
- `dotnet build src/Snapix/Snapix.csproj` (compile aussi sous Linux grâce à `EnableWindowsTargeting`)
- L'installateur (Inno Setup) est produit par GitHub Actions (`.github/workflows/build.yml`).
  Chaque push sur `main` publie une Release `v1.0.N` (installateur + version portable) ; Snapix l'installe automatiquement.

```
src/Snapix/
  Capture/   capture d'écran, overlay de sélection de zone
  Editor/    éditeur, formes, rendu, effets (flou, pixelisation, surligneur)
  Core/      paramètres, historique, raccourcis globaux, intégration Windows
  UI/        icône de notification, fenêtre d'historique, paramètres
installer/   script Inno Setup
```
