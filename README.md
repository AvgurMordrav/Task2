# Запуск проекта

Нужен .NET 10 SDK. Все команды выполняются из папки проекта `Task2`.

Для локального расчёта запустите приложение:

```bash
dotnet run --project GeneticPacking.App
```

Для распределённого расчёта запустите два сервиса в отдельных терминалах:

```bash
dotnet run --project GeneticPacking.Service -- --urls http://127.0.0.1:5000
```

```bash
dotnet run --project GeneticPacking.Service -- --urls http://127.0.0.1:5001
```

В третьем терминале запустите приложение:

```bash
dotnet run --project GeneticPacking.App
```

Выберите режим «Распределённый» и укажите адреса сервисов, каждый с новой строки:

```text
http://127.0.0.1:5000
http://127.0.0.1:5001
```

## Запуск тестов

```bash
dotnet test GeneticPacking.ServiceTests
```
