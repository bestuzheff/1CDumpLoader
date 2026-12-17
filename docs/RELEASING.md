# Выпуск релиза

Релизы публикуются как [GitHub Releases](https://github.com/bestuzheff/1CDumpLoader/releases) в репозитории `bestuzheff/1CDumpLoader`. В release прикладываются готовый архив программы и файл контрольных сумм. В git коммитятся только исходники, документация и скрипты; `artifacts/` и `publish/` находятся в `.gitignore`.

## 1. Подготовка версии

1. Обновите версию в `src/OneCDumpLoader.App/OneCDumpLoader.App.csproj`:
   ```xml
   <Version>1.0.0</Version>
   <FileVersion>1.0.0.0</FileVersion>
   ```
2. Добавьте раздел в [CHANGELOG.md](../CHANGELOG.md) и создайте заметки к релизу в `docs/releases/vX.Y.Z.md`.
3. Закоммитьте изменения и отправьте их в `main`:
   ```powershell
   git add -A
   git commit -m "Release v1.0.0"
   git push origin main
   ```
4. Убедитесь, что CI прошёл: <https://github.com/bestuzheff/1CDumpLoader/actions>.

Версии — по [Semantic Versioning](https://semver.org/lang/ru/): исправления — `1.0.1`, новая функциональность — `1.1.0`, несовместимые изменения — `2.0.0`. Теги — `v1.0.0`, `v1.1.0` и т. д.

## 2. Сборка артефактов

Нужен Windows x64 и установленный .NET SDK 10. Из корня репозитория:

```powershell
pwsh ./scripts/build-release.ps1 -Version 1.0.0
```

Скрипт проверяет, что `<Version>` в проекте совпадает с переданной версией, публикует self-contained сборку и создаёт:

- `artifacts\1CDumpLoader-v1.0.0-win-x64\` — распакованная сборка (`1CDumpLoader.exe`, пять native DLL, `README.md`, `LICENSE`, `CHANGELOG.md`);
- `artifacts\1CDumpLoader-v1.0.0-win-x64.zip` — тот же комплект архивом (внутри архива есть папка верхнего уровня);
- `artifacts\SHA256SUMS.txt` — строка вида `<sha256>  <имя архива>`.

Проверьте сборку перед публикацией: запустите `artifacts\1CDumpLoader-v1.0.0-win-x64\1CDumpLoader.exe` и убедитесь, что окно открывается. Сравните SHA-256:

```powershell
Get-FileHash .\artifacts\1CDumpLoader-v1.0.0-win-x64.zip -Algorithm SHA256
Get-Content .\artifacts\SHA256SUMS.txt
```

Не выкладывайте в release один exe: без пяти DLL рядом он не запустится. Всегда публикуйте zip целиком.

## 3. Тег

Тег должен указывать на тот же коммит, из которого собрана версия:

```powershell
git tag -a v1.0.0 -m "1CDumpLoader 1.0.0"
git push origin v1.0.0
```

Проверить, что тег на GitHub указывает на нужный коммит, можно на странице <https://github.com/bestuzheff/1CDumpLoader/tags>. Пуш тега сам по себе **не создаёт** GitHub Release и не прикладывает файлы — это отдельный шаг.

## 4. Публикация GitHub Release

### Вариант A — через сайт GitHub

1. Откройте <https://github.com/bestuzheff/1CDumpLoader/releases> → **New release** / **Draft a new release**.
2. В поле **Choose a tag** выберите существующий тег `v1.0.0` (не создавайте новый).
3. Заголовок: `1CDumpLoader 1.0.0`.
4. Текст: вставьте содержимое `docs/releases/v1.0.0.md`, при необходимости добавьте строку с SHA-256 архива.
5. Прикрепите файлы (drag & drop или **Attach binaries**):
   - `artifacts/1CDumpLoader-v1.0.0-win-x64.zip`;
   - `artifacts/SHA256SUMS.txt`.
6. Убедитесь, что релиз не отмечен как draft/prerelease, и нажмите **Publish release**.

### Вариант B — через GitHub CLI

Если установлен [GitHub CLI](https://cli.github.com/) и выполнен `gh auth login`:

```powershell
gh release create v1.0.0 `
  .\artifacts\1CDumpLoader-v1.0.0-win-x64.zip `
  .\artifacts\SHA256SUMS.txt `
  --title "1CDumpLoader 1.0.0" `
  --notes-file .\docs\releases\v1.0.0.md `
  --verify-tag
```

Флаг `--verify-tag` не даст создать релиз, если тег ещё не отправлен в GitHub. Последний опубликованный стабильный релиз GitHub помечает как Latest автоматически; при необходимости проверьте это на странице релиза.

### Вариант C — через GitHub REST API

Нужен токен с правом записи Contents (например, fine-grained token с `Contents: Read and write` или PAT со scope `repo`). Токен не коммитьте и не печатайте; в примере он берётся из переменной окружения `GH_TOKEN`:

```powershell
$headers = @{
    Authorization = "Bearer $env:GH_TOKEN"
    'User-Agent' = '1CDumpLoader-release'
    'X-GitHub-Api-Version' = '2022-11-28'
}
$repoApi = 'https://api.github.com/repos/bestuzheff/1CDumpLoader'
$notes = Get-Content .\docs\releases\v1.0.0.md -Raw
$hash = (Get-Content .\artifacts\SHA256SUMS.txt -Raw).Split(' ')[0]
$body = @{
    tag_name = 'v1.0.0'
    name = '1CDumpLoader 1.0.0'
    body = $notes + "`n`nSHA-256 архива: ``$hash``"
    draft = $false
    prerelease = $false
} | ConvertTo-Json -Depth 3

$release = Invoke-RestMethod -Method Post -Uri "$repoApi/releases" -Headers $headers `
    -ContentType 'application/json; charset=utf-8' -Body ([Text.Encoding]::UTF8.GetBytes($body))

foreach ($file in '1CDumpLoader-v1.0.0-win-x64.zip', 'SHA256SUMS.txt') {
    $path = Join-Path (Resolve-Path .\artifacts).Path $file
    Invoke-RestMethod -Method Post -Uri "https://uploads.github.com/repos/bestuzheff/1CDumpLoader/releases/$($release.id)/assets?name=$file" `
        -Headers $headers -InFile $path -ContentType 'application/octet-stream'
}
```

Для больших файлов предпочтительнее `gh release create` или загрузка через сайт. В любом случае имя ассета в API должно совпадать с именем файла.

## 5. Проверка релиза

1. Откройте страницу релиза (<https://github.com/bestuzheff/1CDumpLoader/releases/latest>) и убедитесь, что это не draft/prerelease и что приложены оба файла.
2. Скачайте zip со страницы релиза, проверьте хеш:
   ```powershell
   Get-FileHash .\1CDumpLoader-v1.0.0-win-x64.zip -Algorithm SHA256
   Get-Content .\SHA256SUMS.txt
   ```
   Значения должны совпасть.
3. Распакуйте архив и запустите `1CDumpLoader.exe` из полученной папки.
4. Убедитесь, что бейдж Latest release в README обновился, а ссылка «Releases» ведёт на эту версию.

## Если что-то пошло не так

- **Неверный ассет в выпущенном релизе.** Если релиз уже опубликован, обычно проще выпустить исправление `1.0.1`, а не переписывать тег. Для черновика (draft) просто удалите/замените ассет.
- **Удалить релиз и тег** (осторожно, если релиз уже скачали):
  ```powershell
  gh release delete v1.0.0 --yes
  git push origin :refs/tags/v1.0.0
  git tag -d v1.0.0
  ```
- **Сборка не проходит из-за занятого файла в `bin`/`obj`.** Закройте запущенные экземпляры `1CDumpLoader.exe` и выполните `dotnet clean`, затем повторите публикацию.
