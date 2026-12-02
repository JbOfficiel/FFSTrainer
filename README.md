# FFS Trainer

Trainer pour Fast Food Simulator (Windows 11 x64), en développement. Cette version contient uniquement le
launcher et son système de mise à jour ; aucun cheat n'est encore inclus.

`FFSTrainer.exe` s'installe seul dans `%LOCALAPPDATA%\Programs\FFSTrainer` au premier lancement. Ensuite, il
cherche une nouvelle release au démarrage puis toutes les 30 minutes, la télécharge, vérifie sa taille, son
SHA-256 et sa version, puis se remplace. Si la nouvelle version ne démarre pas, la précédente est restaurée.

Compilation : `dotnet publish src -c Release -p:Version=X.Y.Z -o dist/X.Y.Z`
