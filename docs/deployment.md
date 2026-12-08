# Развёртывание на сервере

В примере Linux-сервер запускает один процесс ASP.NET Core под системной учётной записью `fridgechef`. HTTPS завершается на обратном прокси. Файл базы и ключи защиты данных хранятся отдельно от версии приложения.

## Подготовка сборки

В окружении сборки с Node.js и .NET 10 SDK выполните из корня проекта:

```bash
npm --prefix frontend ci
npm --prefix frontend run build
dotnet publish backend/src/FridgeChef.Api/FridgeChef.Api.csproj -c Release -o .local/release
mkdir -p .local/release/wwwroot
cp -a frontend/dist/. .local/release/wwwroot/
```

Перенесите содержимое `.local/release` в `/opt/fridgechef/app`. На сервере требуется ASP.NET Core Runtime 10. У системной учётной записи должны быть права записи в `/var/lib/fridgechef`, а у файлов конфигурации с учётными данными должны быть ограниченные права доступа.

## Конфигурация процесса

Пример `/etc/fridgechef.env` для `EnvironmentFile`:

```dotenv
ASPNETCORE_ENVIRONMENT=Production
ASPNETCORE_URLS=http://127.0.0.1:5080
ConnectionStrings__Sqlite="Data Source=/var/lib/fridgechef/fridgechef.db;Foreign Keys=True;Default Timeout=30"
DataProtection__KeyPath=/var/lib/fridgechef/keys
Database__Migrate=false
Database__Seed=false
```

Для первоначального создания базы запустите приложение с `Database__InitializeOnly=true`, `Database__Migrate=true` и `Database__Seed=true`. Если требуется первый администратор, задайте `Seed__AdminEmail` и `Seed__AdminPassword` в окружении этого запуска. Для обновлений остановите сервис, сохраните резервную копию базы, выполните миграции отдельным запуском и затем запустите новую версию. Храните резервные копии базы и ключей отдельно. Для копирования базы при работающем процессе используйте SQLite Backup API или команду `.backup`.

Пример блока сервиса systemd:

```ini
[Unit]
Description=FridgeChef Web App
After=network.target

[Service]
User=fridgechef
Group=fridgechef
WorkingDirectory=/opt/fridgechef/app
EnvironmentFile=/etc/fridgechef.env
ExecStart=/usr/bin/dotnet /opt/fridgechef/app/FridgeChef.Api.dll
Restart=on-failure
NoNewPrivileges=true
PrivateTmp=true
ProtectSystem=strict
ReadWritePaths=/var/lib/fridgechef

[Install]
WantedBy=multi-user.target
```

В HTTPS-блоке Nginx направьте запросы на тот же origin приложения:

```nginx
location / {
    proxy_pass http://127.0.0.1:5080;
    proxy_set_header Host $host;
    proxy_set_header X-Forwarded-Proto $scheme;
    proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
}
```

После запуска проверьте `/health`, загрузку прямой ссылки `/recipes` и вход через HTTPS. Для нескольких реплик или высокой конкуренции записей потребуется серверная СУБД и отдельная миграция данных.
