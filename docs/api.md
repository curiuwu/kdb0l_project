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
| Администратор | `/admin/dashboard`, `/admin/users`, `/admin/users/{id}/status`, `/admin/ingredients`, `/admin/recipes` |

Клиент хранит сессию в HttpOnly cookie. Перед запросами записи он получает токен `GET /auth/csrf`, передаёт возвращённое поле `token` в заголовке `X-CSRF-TOKEN` и оставляет включённую передачу cookie. Новый токен нужен при смене состояния аутентификации. При приготовлении ключ идемпотентности позволяет безопасно повторить тот же запрос.

Формат даты срока годности — `YYYY-MM-DD`. Единицы измерения в запросах — `g`, `kg`, `ml`, `l`, `pcs`. Для отображения количеств из ответа используйте базовые `g`, `ml`, `pcs`.
