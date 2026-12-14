# База данных SQLite

Файл локальной базы находится в `data/fridgechef.db`. Сервер берёт путь из `ConnectionStrings__Sqlite`. Начальное наполнение загружается из `backend/seed` при инициализации новой базы. [Схема базы в PNG](FridgeChef-ERD.png) показывает все 16 таблиц, включая 2 служебные таблицы миграций.

```mermaid
erDiagram
    AspNetRoles ||--o{ AspNetUserRoles : grants
    AspNetUsers ||--o{ AspNetUserRoles : receives
    AspNetUsers ||--o{ FridgeItems : stores
    AspNetUsers ||--o{ ShoppingListItems : buys
    AspNetUsers ||--o{ Favorites : saves
    AspNetUsers ||--o{ CookingHistory : cooks
    AspNetUsers ||--o| Preferences : configures
    IngredientCategories ||--o{ Ingredients : classifies
    Ingredients ||--o{ FridgeItems : identifies
    Ingredients ||--o{ ShoppingListItems : identifies
    RecipeCategories ||--o{ Recipes : classifies
    Recipes ||--o{ RecipeIngredients : contains
    Ingredients ||--o{ RecipeIngredients : identifies
    Recipes ||--o{ RecipeSteps : describes
    Recipes ||--o{ Favorites : savedAs
    Recipes ||--o{ CookingHistory : cookedAs
```

Количество хранится в базовой единице ингредиента. Срок годности записывается календарной датой без времени. Для расчёта статуса сервер определяет текущую дату в часовом поясе пользователя. Каждая партия имеет собственный идентификатор и может иметь свой срок.

Избранное связывает пользователя и рецепт, а состав рецепта — рецепт и ингредиент. Для этих связей используются составные ключи. Идемпотентность приготовления опирается на уникальность ключа операции в пределах пользователя. История сохраняет снимок названия блюда, порций и ингредиентов на момент приготовления.

Синонимы и аллергены хранятся в JSON-полях ингредиента. Исключения и аллергены пользователя записываются в JSON-поля настроек. Снимок использованных продуктов хранится в строке истории. Миграция переносит эти данные из прежних таблиц.

Если после обновления один синоним добавлен нескольким продуктам, автоматический откат остановится. Старая схема требует глобально уникальных синонимов. Для возврата к прежней версии используйте резервную копию, сделанную до обновления.

SQLite хранит данные приложения локально и поддерживает транзакции. При переносе на сервер держите файл базы на локальном диске процесса. Для резервного копирования при работающем приложении используйте SQLite Backup API или `.backup`.
