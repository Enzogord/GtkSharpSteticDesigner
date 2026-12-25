# Дизайнер Stetic для GTK# 2.12.45

Читает `gui.stetic` и создаёт код диалогов без MonoDevelop. Готов первый этап: генератор, консольная команда и тесты.

## Команда

```
dotnet build
stetic check <проект> [вид]
stetic generate <проект> <вид> [--force]
```

Файл программы: `src/SteticDesigner.Cli/bin/Debug/net48/stetic.exe`. `check` только читает. `generate` меняет один файл и не трогает его без `--force`, если он отличается от разметки по смыслу. Перед запуском проект должен быть собран: свойства и события контролов берутся из библиотек.

## Тесты

`dotnet test`. Соответствие оригиналу проверяется на снимке Sample из `tests/SteticDesigner.Tests/Fixtures`. Известные расхождения и их причины лежат в `*.known.txt`, любое изменение этого списка роняет тест.

- Обновить снимок: `python -I tests/make-fixtures.py <stetic.exe> <каталог проекта> <имя>`
- Принять новый список: `python -I tests/accept-differences.py <имя>`, затем вписать причины
