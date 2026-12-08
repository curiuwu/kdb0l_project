# База данных SQLite

Файл локальной базы находится в `data/fridgechef.db`. Сервер берёт путь из `ConnectionStrings__Sqlite`. Начальное наполнение загружается из `backend/seed` при инициализации новой базы.

```mermaid
erDiagram
    AspNetUsers ||--o{ FridgeItems : stores
    AspNetUsers ||--o{ ShoppingListItems : buys
    AspNetUsers ||--o{ Favorites : saves
    AspNetUsers ||--o{ CookingHistory : cooks
    AspNetUsers ||--o| UserPreferences : configures
    IngredientCategories ||--o{ Ingredients : classifies
    Ingredients ||--o{ IngredientAliases : has
    Ingredients ||--o{ IngredientAllergens : describes
    Ingredients ||--o{ FridgeItems : identifies
    Ingredients ||--o{ ShoppingListItems : identifies
    RecipeCategories ||--o{ Recipes : classifies
    Recipes ||--o{ RecipeIngredients : contains
    Ingredients ||--o{ RecipeIngredients : identifies
    Recipes ||--o{ RecipeSteps : describes
    Recipes ||--o{ Favorites : savedAs
    Recipes ||--o{ CookingHistory : cookedAs
    CookingHistory ||--o{ CookingHistoryItems : snapshots
    UserPreferences ||--o{ UserExcludedIngredients : excludes
    UserPreferences ||--o{ UserAllergens : excludes
    Ingredients ||--o{ UserExcludedIngredients : identifies
```

Количество хранится в базовой единице ингредиента. Срок годности записывается календарной датой без времени. Для расчёта статуса сервер определяет текущую дату в часовом поясе пользователя. Каждая партия имеет собственный идентификатор и может иметь свой срок.

Избранное связывает пользователя и рецепт, а состав рецепта — рецепт и ингредиент. Для этих связей используются составные ключи. Идемпотентность приготовления опирается на уникальность ключа операции в пределах пользователя. История сохраняет снимок названия блюда, порций и ингредиентов на момент приготовления.

SQLite хранит данные приложения локально и поддерживает транзакции. При переносе на сервер держите файл базы на локальном диске процесса. Для резервного копирования при работающем приложении используйте SQLite Backup API или `.backup`.
