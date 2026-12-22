# FFS Trainer

Trainer pour Fast Food Simulator (Windows 11 x64), pour les parties solo.

`FFSTrainer.exe` s'installe seul dans `%LOCALAPPDATA%\Programs\FFSTrainer` au premier lancement. Ensuite, il
cherche une nouvelle release au démarrage puis toutes les 30 minutes, la télécharge, vérifie sa taille, son
SHA-256 et sa version, puis se remplace. Si la nouvelle version ne démarre pas, la précédente est restaurée.

Les cheats modifient en mémoire quelques instructions des Blueprints du jeu, après avoir vérifié que le code
trouvé est exactement celui attendu, et remettent le code d'origine à la désactivation. Rien n'est injecté et
aucun fichier du jeu n'est modifié. Tous les cheats sont désactivés au lancement et suspendus en multijoueur.

Compilation : `dotnet publish src -c Release -p:Version=X.Y.Z -p:DebugType=none -o dist/X.Y.Z`

Vérification avant publication, jeu lancé, en lecture seule : `UpdaterTests.exe --verify`

Après une mise à jour du jeu : `dotnet run --project tools/dump -c Release -- <oodle-data-shared.dll> <dossier>` extrait
le code des Blueprints en texte, à comparer avec les emplacements listés par `UpdaterTests.exe --list`.
