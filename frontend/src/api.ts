import axios from 'axios';

export type Unit = 'g' | 'kg' | 'ml' | 'l' | 'pcs';
export type Ingredient = { id: string; name: string; category: string; baseUnit: Unit; imageUrl?: string };
export type FridgeItem = { id: string; ingredientId: string; name: string; category: string; quantity: number; unit: Unit; expirationDate?: string; createdAt: string; status: string };
export type RecipeIngredient = {
  ingredientId: string; name: string; quantity: number; unit: Unit; isOptional: boolean;
  availableQuantity?: number; missingQuantity?: number;
  substitutions?: Array<{ ingredientId: string; name: string; quantity: number; unit: Unit }>;
};
export type RecipeStep = { number: number; instruction: string; durationSeconds?: number };
export type Recipe = {
  id: string; recipeId?: string; title: string; description: string; shortDescription?: string; imageUrl?: string;
  category: string; categorySlug?: string; cuisine: string; cookingTimeMinutes: number; difficulty: string; servings: number;
  matchPercentage?: number; canCook?: boolean; missingIngredients?: RecipeIngredient[]; availableIngredients?: RecipeIngredient[];
  ingredients?: RecipeIngredient[]; steps?: RecipeStep[]; reason?: string; score?: number; expiringIngredients?: string[];
  groups?: string[]; tags?: string[];
};
export type Preferences = { preferredCookingTimeMinutes: number | null; strictTimeLimit: boolean; vegetarian: boolean; vegan: boolean; timeZone: string; preferredCategoryIds: string[]; excludedIngredientIds: string[]; allergens: string[] };

const api = axios.create({ baseURL: '/api/v1', withCredentials: true });
let csrf: Promise<string> | undefined;
export const resetCsrf = () => { csrf = undefined; };
export const statusOf = (error: unknown) => axios.isAxiosError(error) ? error.response?.status : undefined;
export function messageOf(error: unknown) {
  if (!axios.isAxiosError(error)) return error instanceof Error ? error.message : 'Запрос не выполнен.';
  const body = error.response?.data;
  if (body && typeof body === 'object') {
    if (body.errors) return Object.values(body.errors).flat().join(' ');
    if (body.title) return body.title;
  }
  return error.response ? 'Запрос не выполнен.' : 'Сервер недоступен. Попробуйте ещё раз.';
}
function token() {
  csrf ??= api.get<{ token: string }>('/auth/csrf').then(r => r.data.token).catch(error => {
    resetCsrf();
    throw error;
  });
  return csrf;
}
async function state<T>(method: 'post' | 'put' | 'delete' | 'patch', url: string, data?: unknown): Promise<T> {
  const send = async () => (await api.request<T>({ url, method, data, headers: { 'X-CSRF-TOKEN': await token() } })).data;
  try { return await send(); }
  catch (error) {
    if (statusOf(error) !== 400 || !/CSRF/i.test(messageOf(error))) throw error;
    resetCsrf();
    return send();
  }
}

export const client = {
  me: () => api.get<{ id: string; displayName: string; email: string; roles: string[] }>('/auth/me')
    .then(r => r.data).catch(error => { if (statusOf(error) === 401) return null; throw error; }),
  login: async (data: { email: string; password: string }) => { await state<void>('post', '/auth/login', data); resetCsrf(); },
  register: async (data: { displayName: string; email: string; password: string; confirmPassword: string }) => { await state<void>('post', '/auth/register', data); resetCsrf(); },
  logout: async () => { await state<void>('post', '/auth/logout'); resetCsrf(); },
  ingredients: (query = '', signal?: AbortSignal) =>
    api.get<Ingredient[]>('/ingredients/search', { params: { query }, signal }).then(r => r.data),
  ingredient: (id: string, signal?: AbortSignal) =>
    api.get<Ingredient>(`/ingredients/${encodeURIComponent(id)}`, { signal }).then(r => r.data),
  allIngredients: () => api.get<Ingredient[]>('/ingredients').then(r => r.data),
  categories: () => api.get<{ id: string; name: string; slug: string }[]>('/recipe-categories').then(r => r.data),
  fridge: () => api.get<FridgeItem[]>('/fridge').then(r => r.data),
  expiring: () => api.get<FridgeItem[]>('/fridge/expiring').then(r => r.data),
  addFridge: (item: { ingredientId: string; quantity: number; unit: Unit; expirationDate?: string }) => state<FridgeItem>('post', '/fridge', item),
  updateFridge: (id: string, item: { ingredientId: string; quantity: number; unit: Unit; expirationDate?: string }) => state<void>('put', `/fridge/${id}`, item),
  deleteFridge: (id: string) => state<void>('delete', `/fridge/${id}`),
  importFridge: (items: { ingredientId: string; quantity: number; unit: Unit; expirationDate?: string }[]) => state<void>('post', '/fridge/import', items),
  recipes: (params: Record<string, unknown>) => api.get<{ items: Recipe[]; total: number; page: number; pageSize: number }>('/recipes', { params }).then(r => r.data),
  recipe: (id: string) => api.get<Recipe>(`/recipes/${id}`).then(r => r.data),
  match: (id: string, data: { servings?: number; items?: { ingredientId: string; quantity: number; unit: Unit; expirationDate?: string }[]; timeZone?: string }) => state<Recipe>('post', `/recipes/${id}/match`, data),
  recommendations: (servings?: number) => api.get<Recipe[]>('/recommendations', { params: { servings } }).then(r => r.data),
  preview: (items: { ingredientId: string; quantity: number; unit: Unit; expirationDate?: string }[], servings?: number) => state<Recipe[]>('post', '/recommendations/preview', { items, servings, timeZone: Intl.DateTimeFormat().resolvedOptions().timeZone }),
  cook: (id: string, data: { servings: number; idempotencyKey: string; deduct?: boolean }) => state<void>('post', `/recipes/${id}/cook`, data),
  favorites: () => api.get<Recipe[]>('/favorites').then(r => r.data),
  toggleFavorite: (id: string, exists: boolean) => exists ? state<void>('delete', `/favorites/${id}`) : state<void>('post', `/favorites/${id}`),
  preferences: () => api.get<Preferences>('/preferences').then(r => r.data),
  savePreferences: (data: Omit<Preferences, 'allergens'> & { allergenIds: string[] }) => state<void>('put', '/preferences', data),
  get: <T>(url: string, params?: Record<string, unknown>) => api.get<T>(url, { params }).then(r => r.data),
  post: <T>(url: string, data?: unknown) => state<T>('post', url, data),
  put: <T>(url: string, data?: unknown) => state<T>('put', url, data),
  patch: <T>(url: string, data?: unknown) => state<T>('patch', url, data),
  del: <T>(url: string) => state<T>('delete', url),
};
