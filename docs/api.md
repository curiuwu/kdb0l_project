# REST API

Публичный префикс — `/api/v1`. Обмен данными идёт в JSON, ошибки возвращаются в формате Problem Details. В режиме разработки доступна [Swagger UI](http://127.0.0.1:5080/swagger).

| Раздел | Основные маршруты |
| --- | --- |
| Аккаунт | `/auth/register`, `/auth/login`, `/auth/logout`, `/auth/me`, `/auth/csrf`, `/auth/profile`, `/auth/password` |
| Ингредиенты | `/ingredients`, `/ingredients/search`, `/ingredients/{id}`, `/ingredient-categories` |
| Холодильник | `/fridge`, `/fridge/{id}`, `/fridge/expiring`, `/fridge/import` |
| Рецепты | `/recipes`, `/recipes/{id}`, `/recipes/{id}/match`, `/recipes/{id}/cook`, `/recipe-categories` |
| Рекомендации | `/recommendations`, `/recommendations/preview` |
| Покупки | `/shopping-list`, `/shopping-list/{id}`, `/shopping-list/from-recipes`, `/shopping-list/completed`, `/shopping-list/transfer-to-fridge` |
| Пользователь | `/favorites`, `/favorites/{recipeId}`, `/history`, `/preferences` |
| Управление | `/admin/dashboard`, `/admin/users`, `/admin/users/{id}/status`, `/admin/users/{id}/role`, `/admin/ingredients`, `/admin/recipes` |

Клиент хранит сессию в HttpOnly cookie. Перед запросами записи он получает токен `GET /auth/csrf`, передаёт возвращённое поле `token` в заголовке `X-CSRF-TOKEN` и оставляет включённую передачу cookie. Новый токен нужен при смене состояния аутентификации. При приготовлении ключ идемпотентности позволяет безопасно повторить тот же запрос.

Формат даты срока годности — `YYYY-MM-DD`. Единицы измерения в запросах — `g`, `kg`, `ml`, `l`, `pcs`. Для отображения количеств из ответа используйте базовые `g`, `ml`, `pcs`.

Поиск ингредиентов использует SQLite FTS5 по названию, синонимам и категории. Запрос `GET /ingredients/search?query=рыба` возвращает конкретные продукты, например лосося и треску. Можно вводить начала слов в любом порядке, например `раст мас`. Точное название поднимается выше других совпадений. В ответ попадает до 100 совпадений, а пустой запрос возвращает первые 20 активных ингредиентов.

Верхняя строка поиска показывает подсказки из каталога ингредиентов и открывает страницу `/search?q=...` с продуктами и рецептами. Поле «Поиск по запасам» в холодильнике фильтрует личные партии.

`PUT /shopping-list/{id}` с телом `{"isCompleted":true}` в одной транзакции добавляет партию в холодильник без даты срока годности и удаляет позицию из покупок. Повтор запроса не создаёт вторую партию. Для покупок, отмеченных до обновления, доступен прежний пакетный перенос.

В ответе подбора поле `ingredients[].substitutions` перечисляет фактически подобранные замены с полями `ingredientId`, `name`, `quantity` и `unit`. В запросе `POST /recipes/{id}/match` можно передать `optionalIngredientIds` для расчёта выбранных необязательных ингредиентов.

Роль `User` открывает личные функции. `CatalogEditor` дополнительно управляет ингредиентами, рецептами и категориями. `Admin` также видит показатели и управляет пользователями. `GET /admin/users` возвращает массив `roles` для каждого пользователя. Администратор назначает роль через `PUT /admin/users/{id}/role` с телом `{"role":"CatalogEditor"}` и изменяет статус через `PATCH /admin/users/{id}/status`.
