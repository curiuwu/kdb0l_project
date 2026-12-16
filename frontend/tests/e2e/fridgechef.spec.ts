import { randomUUID } from 'node:crypto';
import { expect, test, type Page } from '@playwright/test';

const api = '/api/v1';

type Ingredient = { ingredientId: string; name: string; quantity: number; unit: string; isOptional: boolean };
type Recipe = { id: string; title: string; servings: number; ingredients: Ingredient[] };

async function mutate(page: Page, path: string, method: 'POST' | 'PUT' | 'DELETE', status: number, data?: unknown) {
  const csrf = await page.request.get(`${api}/auth/csrf`);
  expect(csrf.ok()).toBe(true);
  const { token } = await csrf.json() as { token: string };
  const response = await page.request.fetch(`${api}${path}`, { method, data, headers: { 'X-CSRF-TOKEN': token } });
  expect(response.status(), `${method} ${path}: ${await response.text()}`).toBe(status);
  return response;
}

async function newAccount(page: Page) {
  const email = `${randomUUID()}@playwright.test`;
  const password = `Recipe!${randomUUID()}8a`;
  await mutate(page, '/auth/register', 'POST', 201, { displayName: 'Кулинар', email, password, confirmPassword: password });
  await mutate(page, '/auth/login', 'POST', 204, { email, password });
}

async function omelette(page: Page): Promise<Recipe> {
  const catalog = await page.request.get(`${api}/recipes`, { params: { search: 'Омлет с сыром' } });
  expect(catalog.ok()).toBe(true);
  const { items } = await catalog.json() as { items: Recipe[] };
  const response = await page.request.get(`${api}/recipes/${items[0].id}`);
  expect(response.ok()).toBe(true);
  return response.json();
}

test('новый аккаунт открывает холодильник, подборку и рецепт', async ({ page }) => {
  await page.goto('/login');
  await page.getByRole('button', { name: /нет аккаунта/i }).click();
  await page.getByLabel('Имя', { exact: true }).fill('Кулинар');
  await page.getByLabel('Email', { exact: true }).fill(`${randomUUID()}@playwright.test`);
  const password = `Recipe!${randomUUID()}8a`;
  await page.getByLabel('Пароль', { exact: true }).fill(password);
  await page.getByLabel('Подтверждение пароля', { exact: true }).fill(password);
  await page.getByRole('button', { name: 'Зарегистрироваться', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Мой холодильник' })).toBeVisible();
  const recipe = await omelette(page);
  const ingredient = recipe.ingredients.find(item => !item.isOptional)!;
  await page.getByRole('button', { name: 'Добавить продукт', exact: true }).first().click();
  const dialog = page.getByRole('dialog', { name: 'Добавить продукт' });
  await dialog.getByLabel('Продукт', { exact: true }).fill(ingredient.name);
  await dialog.getByRole('button', { name: new RegExp(`^${ingredient.name}\\s`, 'i') }).first().click();
  await dialog.getByLabel('Количество', { exact: true }).fill(String(ingredient.quantity));
  await dialog.getByRole('button', { name: 'Сохранить продукт' }).click();
  await expect(page.getByRole('heading', { name: ingredient.name, exact: true })).toBeVisible();

  await page.goto('/fridge');
  await expect(page.getByRole('heading', { name: /холодильник/i }).first()).toBeVisible();
  await page.goto('/recommendations');
  await expect(page.getByRole('heading', { name: /рекомендации|подбор/i }).first()).toBeVisible();
  await page.goto(`/recipes/${recipe.id}`);
  await expect(page.getByRole('heading', { name: recipe.title })).toBeVisible();
  await expect(page.getByRole('heading', { name: /ингредиенты/i }).first()).toBeVisible();
  await page.getByRole('button', { name: 'В избранное', exact: true }).click();
  await expect(page.getByRole('button', { name: 'В избранном', exact: true })).toBeVisible();
  await page.goto('/favorites');
  await page.getByLabel('Поиск в избранном').fill('омлет');
  await expect(page.getByRole('heading', { name: recipe.title })).toBeVisible();
  await page.getByRole('button', { name: `Убрать из избранного: ${recipe.title}` }).click();
  await expect(page.getByRole('heading', { name: 'В избранном пока пусто' })).toBeVisible();
});

test('глобальный поиск находит лосося и сохраняет его в гостевой холодильник', async ({ page }) => {
  await page.goto('/');

  const search = page.getByLabel('Поиск продуктов и рецептов', { exact: true });
  await search.fill('рыба');
  const suggestions = page.getByRole('listbox', { name: 'Подсказки продуктов', exact: true });
  await expect(suggestions.getByText('Лосось', { exact: true })).toBeVisible();

  await search.press('Enter');
  await expect(page).toHaveURL(/\/search\?/);
  await expect.poll(() => new URL(page.url()).searchParams.get('q')).toBe('рыба');

  const recipeResults = page.getByRole('region', { name: 'Рецепты', exact: true });
  await expect(recipeResults.getByRole('heading', { name: 'Лосось со спаржей', exact: true })).toBeVisible();

  const productResults = page.getByRole('region', { name: 'Продукты', exact: true });
  const salmon = productResults.getByRole('link', { name: /Лосось/ });
  await expect(salmon).toHaveAttribute('href', /\/fridge\?add=1&ingredientId=.+/);
  await salmon.click();
  await expect(page).toHaveURL(/\/fridge(?:\?|$)/);

  const dialog = page.getByRole('dialog', { name: 'Добавить продукт', exact: true });
  await expect(dialog.getByLabel('Продукт', { exact: true })).toHaveValue('Лосось');
  await expect(dialog.getByRole('combobox', { name: 'Единица измерения', exact: true })).toHaveValue('g');
  await dialog.getByLabel('Количество', { exact: true }).fill('250');
  await dialog.getByRole('button', { name: 'Сохранить продукт', exact: true }).click();

  await expect(dialog).toHaveCount(0);
  await expect(page.getByRole('heading', { name: 'Лосось', exact: true })).toBeVisible();

  const fridgeSearch = page.getByLabel('Поиск продуктов и рецептов', { exact: true });
  await fridgeSearch.fill('рыба');
  const fridgeSuggestions = page.getByRole('listbox', { name: 'Подсказки продуктов', exact: true });
  await fridgeSuggestions.getByText('Лосось', { exact: true }).click();
  await expect(page).toHaveURL(/\/fridge(?:\?|$)/);
  const secondDialog = page.getByRole('dialog', { name: 'Добавить продукт', exact: true });
  await expect(secondDialog.getByLabel('Продукт', { exact: true })).toHaveValue('Лосось');
  await expect(secondDialog.getByRole('combobox', { name: 'Единица измерения', exact: true })).toHaveValue('g');
});

test('завершение приготовления меняет холодильник и отображается в истории', async ({ page }) => {
  await newAccount(page);
  const recipe = await omelette(page);
  for (const ingredient of recipe.ingredients.filter(item => !item.isOptional)) {
    await mutate(page, '/fridge', 'POST', 201, { ...ingredient, quantity: ingredient.quantity * 2 });
  }
  await page.goto(`/recipes/${recipe.id}`);
  await expect(page.getByRole('heading', { name: recipe.title })).toBeVisible();

  const increment = page.getByRole('button', { name: /увеличить/i }).first();
  for (let index = 0; index < recipe.servings; index++) await increment.click();
  await page.getByRole('button', { name: /приготовить и списать продукты/i }).click();
  await page.getByRole('button', { name: 'Подтвердить списание' }).click();
  await expect(page.getByRole('dialog')).toHaveCount(0);
  await page.goto('/history');
  await expect(page.getByText(recipe.title, { exact: true }).first()).toBeVisible();
  const fridge = await page.request.get(`${api}/fridge`);
  expect(await fridge.json()).toEqual([]);
});

test('недостающие продукты отображаются в покупках и переносятся в холодильник', async ({ page }) => {
  await newAccount(page);
  const recipe = await omelette(page);
  await page.goto(`/recipes/${recipe.id}`);
  await expect(page.getByRole('heading', { name: recipe.title })).toBeVisible();
  const add = page.getByRole('button', { name: /добавить.*покупк|в список покупок/i }).first();
  await expect(add).toBeVisible();
  await add.click();

  await expect.poll(async () => {
    const list = await page.request.get(`${api}/shopping-list`);
    return (await list.json() as unknown[]).length;
  }).toBeGreaterThan(0);
  await page.goto('/shopping-list');
  await expect(page.getByRole('heading', { name: /список покупок/i })).toBeVisible();
  const list = await page.request.get(`${api}/shopping-list`);
  const [item] = await list.json() as { id: string; name: string }[];
  await expect(page.getByText(item.name, { exact: true }).first()).toBeVisible();
  const purchase = page.locator('.shopping-items article').filter({ hasText: item.name });
  await purchase.getByRole('checkbox').click();
  await expect(page.getByText('Покупка добавлена в холодильник')).toBeVisible();
  await expect(purchase).toHaveCount(0);
  await expect(page.getByRole('dialog')).toHaveCount(0);
  await page.goto('/fridge');
  await expect(page.getByText(item.name, { exact: true }).first()).toBeVisible();
});

test('главная сохраняет адаптивную сетку на контрольных ширинах', async ({ page }, testInfo) => {
  await page.goto('/');
  await expect(page.getByRole('heading', { name: 'Паста с песто и томатами' })).toBeVisible();
  for (const width of [375, 768, 1024, 1440, 1920]) {
    await page.setViewportSize({ width, height: 900 });
    const navigation = page.getByRole('navigation', { name: width <= 960 ? 'Мобильное меню' : 'Основное меню' });
    await expect(navigation).toBeVisible();
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(width);
    if (width === 375 || width === 1440) await page.screenshot({ path: testInfo.outputPath(`home-${width}.png`) });
  }
});

test('мобильный холодильник показывает просроченную партию', async ({ page }) => {
  await page.setViewportSize({ width: 375, height: 812 });
  await newAccount(page);
  const recipe = await omelette(page);
  const ingredient = recipe.ingredients.find(item => !item.isOptional)!;
  const expirationDate = new Date(Date.now() - 3 * 86_400_000).toISOString().slice(0, 10);
  await mutate(page, '/fridge', 'POST', 201, { ...ingredient, expirationDate });
  await page.goto('/fridge');
  await expect(page.getByText(/просрочен/i).first()).toBeVisible();
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(375);
  const result = await mutate(page, `/recipes/${recipe.id}/match`, 'POST', 200, { servings: recipe.servings });
  expect((await result.json()).matchPercentage).toBe(0);
});

test('администратор публикует новый рецепт, и он появляется в каталоге', async ({ page }) => {
  const email = process.env.E2E_ADMIN_EMAIL;
  const password = process.env.E2E_ADMIN_PASSWORD;
  test.skip(!email || !password, 'Требуется отдельная администрационная учётная запись тестовой базы.');
  await mutate(page, '/auth/login', 'POST', 204, { email, password });
  await page.goto('/admin');
  await expect(page.getByRole('heading', { name: /администр|управление/i }).first()).toBeVisible();

  const suffix = randomUUID().slice(0, 8);
  const ingredientResponse = await mutate(page, '/admin/ingredients', 'POST', 201, {
    name: `Яблоко ${suffix}`, categorySlug: 'fruit', baseUnit: 'g', isVegan: true, isVegetarian: true,
  });
  const ingredient = await ingredientResponse.json() as { id: string };
  const title = `Яблочная закуска ${suffix}`;
  const recipeResponse = await mutate(page, '/admin/recipes', 'POST', 201, {
    title, description: 'Яблочная закуска.', cuisine: 'Домашняя', categorySlug: 'snacks', difficulty: 'Easy',
    cookingTimeMinutes: 5, servings: 1, isPublished: false,
    ingredients: [{ ingredientId: ingredient.id, quantity: 150 }], steps: [{ instruction: 'Нарежьте яблоко.' }],
  });
  const recipe = await recipeResponse.json() as { id: string };
  await mutate(page, `/admin/recipes/${recipe.id}/publish`, 'POST', 204, { isPublished: true });
  await page.goto(`/recipes/${recipe.id}`);
  await expect(page.getByRole('heading', { name: title })).toBeVisible();
});
