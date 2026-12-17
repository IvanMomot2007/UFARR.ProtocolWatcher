# UFARR Protocol Watcher

## Updates

The application checks the latest stable GitHub Release from the **Проверить обновления** button. It verifies the downloaded ZIP against the SHA-256 checksum published with the release, preserves `config.txt` and `error_log.txt`, then restarts itself after installing.

To publish an update, push a semantic version tag such as `v1.0.1`. The GitHub Actions workflow builds a self-contained `win-x64` package and attaches it and its checksum to a GitHub Release. The app's initial version is `1.0.0`; later releases use the version from their tag.

Telegram settings are local application data and should not be committed to the repository.
git push -u origin main