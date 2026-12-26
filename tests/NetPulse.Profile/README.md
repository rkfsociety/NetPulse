# Профилирование таблицы

Требуется Windows и .NET 10 SDK. Тест создаёт 500 соединений в памяти, открывает
реальное окно Avalonia и измеряет процесс за 10 секунд после прогрева.
Обычный режим обновляется раз в секунду. `NETPULSE_PROFILE_STRESS=1` включает
10 обновлений в секунду с перестановкой снимков. Это стресс-сценарий.

```powershell
dotnet build tests/NetPulse.Profile -c Release --warnaserror
$env:NETPULSE_PROFILE_VERIFY = '1'
dotnet run --project tests/NetPulse.Profile -c Release --no-build
Remove-Item Env:NETPULSE_PROFILE_VERIFY
```

Проверка после замера охватывает поиск, группировку, фильтр, сортировку,
прокрутку, число реализованных контейнеров и повторное использование иконки.
Для замера внутри PCPulse передайте скрипту каталог сборки профилировщика,
новый отсутствующий каталог данных и путь к PCPulse.exe. Скрипт использует
Windows PowerShell 5.1 и UI Automation для открытия тестового модуля.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/NetPulse.Profile/run-host-profile.ps1 `
  -ProfileBin (Resolve-Path tests/NetPulse.Profile/bin/Release/net10.0-windows).Path `
  -Root (Join-Path $env:TEMP ([guid]::NewGuid().ToString())) `
  -HostExe C:\github\PCPulse\src\PCPulse.App\bin\Release\net10.0\PCPulse.exe
```

Скрипт завершает только созданный им процесс. Каталог данных сохраняется
для просмотра результата и журналов. Для сравнения версий собирайте обе
в одинаковой конфигурации. Рабочий набор включает память Avalonia и хоста.


## Синтетическая проверка панели

```powershell
$env:NETPULSE_PROFILE_DASHBOARD = '1'
$env:NETPULSE_DASHBOARD_OUTPUT = "$env:TEMP\netpulse-dashboard"
dotnet run --project tests/NetPulse.Profile -c Release
```

Стенд открывает настоящее представление в отдельном временном каталоге,
передаёт только синтетические снимки в UI-проекцию и проверяет отсутствие
нереальных начальных значений, сохранение окна из 60 замеров, отображение
источника, адаптеров и сброс при разрыве. Сохраняет широкую и компактную
визуализации с явной пометкой синтетического снимка. Не запускает
мониторинг, ICMP, фильтрацию, системный автозапуск или обновления.
Обычный профиль сценария 500 соединений остаётся прежним при отсутствии
переменной `NETPULSE_PROFILE_DASHBOARD`.
