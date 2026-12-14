import { FormEvent, useEffect, useMemo, useRef, useState } from 'react';
import { Link, useNavigate, useParams } from 'react-router-dom';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  AlertCircle, Check, ChevronLeft, ChevronRight, Clock3, Heart, ListPlus,
  PackageCheck, Plus, ShoppingBag, TimerReset, Trash2, UtensilsCrossed,
} from 'lucide-react';
import { client } from './api';
import { RecipeCard, useSession } from './Workspace';
import './features.css';

type Unit = 'g' | 'ml' | 'pcs' | 'kg' | 'l';
type Ingredient = { id: string; name: string; category: string; baseUnit: Unit };
type RecipeIngredient = {
  ingredientId: string; name: string; quantity: number; unit: Unit; isOptional: boolean;
  availableQuantity?: number; missingQuantity?: number;
  substitutions?: Array<{ ingredientId: string; name: string; quantity: number; unit: Unit }>;
};
type Step = { number: number; instruction: string; durationSeconds?: number };
type Recipe = {
  id: string; title: string; description: string; shortDescription?: string; imageUrl?: string;
  category: string; cuisine: string; cookingTimeMinutes: number; difficulty: string; servings: number;
  ingredients?: RecipeIngredient[]; steps?: Step[]; matchPercentage?: number; canCook?: boolean;
  reason?: string; missingIngredients?: RecipeIngredient[]; expiringIngredients?: string[];
  excludedOptionalIngredients?: string[];
};
type ShoppingItem = { id: string; ingredientId: string; name: string; category: string; quantity: number; unit: Unit; isCompleted: boolean };
type HistoryItem = { ingredientId: string; ingredientName: string; quantity: number; unit: Unit };
type History = { id: string; recipeId: string; recipeTitle: string; servings: number; cookedAt: string; productsDeducted: boolean; items: HistoryItem[] };
type Catalog = { items: Recipe[]; total: number };

const units: Record<Unit, string> = { g: 'г', ml: 'мл', pcs: 'шт.', kg: 'кг', l: 'л' };
const formatNumber = (value: number) => new Intl.NumberFormat('ru-RU', { maximumFractionDigits: 3 }).format(value);
const substitutionText = (item: RecipeIngredient) => item.substitutions?.length
  ? item.substitutions.map(substitution => `${substitution.name} — ${formatNumber(substitution.quantity)} ${units[substitution.unit] || substitution.unit}`).join(', ')
  : null;
const api = {
  get: <T,>(path: string) => client.get(path) as Promise<T>,
  post: <T,>(path: string, value?: unknown) => client.post<T>(path, value),
  put: <T,>(path: string, value?: unknown) => client.put<T>(path, value),
  del: <T,>(path: string) => client.del<T>(path),
};

function Problem({ error, compact = false }: { error: unknown; compact?: boolean }) {
  const message = (error as { response?: { data?: { title?: string; detail?: string } } })?.response?.data;
  return <p className={`feature-problem${compact ? ' compact' : ''}`} role="alert"><AlertCircle size={18}/>{message?.detail || message?.title || 'Не удалось выполнить действие. Повторите попытку.'}</p>;
}

function Image({ recipe, className = '' }: { recipe: Recipe; className?: string }) {
  return recipe.imageUrl
    ? <img className={className} src={recipe.imageUrl} alt={recipe.title}/>
    : <div className={`recipe-fallback ${className}`} aria-hidden="true"><UtensilsCrossed/></div>;
}

function useRecipe(id: string) {
  return useQuery({ queryKey: ['recipe', id], queryFn: () => api.get<Recipe>(`/recipes/${id}`), enabled: Boolean(id) });
}

function guestItems() {
  try { return JSON.parse(localStorage.getItem('fridgechef-guest-fridge') || '[]') as Array<{ ingredientId: string; quantity: number; unit: Unit; expirationDate?: string }>; }
  catch { return []; }
}

export function RecipePage() {
  const { id = '' } = useParams();
  const navigate = useNavigate();
  const { data: session } = useSession();
  const cache = useQueryClient();
  const recipe = useRecipe(id);
  const favorites = useQuery({ queryKey: ['favorites'], queryFn: client.favorites, enabled: !!session });
  const saved = favorites.data?.some(item => item.id === id) ?? false;
  const favorite = useMutation({ mutationFn: () => client.toggleFavorite(id, saved), onSuccess: () => cache.invalidateQueries({ queryKey: ['favorites'] }) });
  const [servings, setServings] = useState<number>();
  const [step, setStep] = useState(0);
  const [optionalIds, setOptionalIds] = useState<string[]>([]);
  const [confirmCook, setConfirmCook] = useState(false);
  const [timer, setTimer] = useState<number>();
  const operationKey = useRef<string | null>(null);

  useEffect(() => {
    if (recipe.data) setServings(recipe.data.servings);
    setOptionalIds([]);
    setConfirmCook(false);
  }, [recipe.data?.id]);
  useEffect(() => { operationKey.current = null; }, [id, servings, optionalIds]);
  const match = useQuery({
    queryKey: ['match', id, servings, optionalIds, session?.id],
    enabled: Boolean(id && servings),
    queryFn: () => api.post<Recipe>(`/recipes/${id}/match`, {
      servings, optionalIngredientIds: optionalIds, items: guestItems(),
      timeZone: Intl.DateTimeFormat().resolvedOptions().timeZone,
    }),
  });
  const shopping = useMutation({
    mutationFn: () => api.post<void>('/shopping-list/from-recipes', { recipeIds: [id], servings: { [id]: servings } }),
    onSuccess: () => navigate('/shopping-list'),
  });
  const cook = useMutation({
    mutationFn: () => api.post<void>(`/recipes/${id}/cook`, {
      servings, optionalIngredientIds: optionalIds, deduct: true, idempotencyKey: operationKey.current ??= crypto.randomUUID(),
    }),
    onSuccess: () => {
      cache.invalidateQueries({ queryKey: ['fridge'] });
      cache.invalidateQueries({ queryKey: ['recommendations'] });
      cache.invalidateQueries({ queryKey: ['history'] });
      cache.invalidateQueries({ queryKey: ['favorites'] });
      cache.invalidateQueries({ queryKey: ['recipes'] });
      cache.invalidateQueries({ queryKey: ['home-recipes'] });
      cache.invalidateQueries({ queryKey: ['match'] });
      operationKey.current = null;
      setConfirmCook(false);
      navigate('/history');
    },
  });
  const details = recipe.data;
  const evaluated = match.data;
  const currentStep = details?.steps?.[step];
  useEffect(() => { setTimer(undefined); }, [step, id]);

  useEffect(() => {
    if (!timer || timer <= 0) return;
    const handle = window.setTimeout(() => setTimer(value => (value ? value - 1 : value)), 1000);
    return () => window.clearTimeout(handle);
  }, [timer]);

  if (recipe.isLoading) return <div className="feature-loading">Открываем рецепт…</div>;
  if (!details || recipe.error) return <Problem error={recipe.error}/>;

  const ingredients = evaluated?.ingredients || details.ingredients || [];
  const canDeduct = evaluated?.canCook && !match.isFetching
    && !ingredients.some(item => item.isOptional && optionalIds.includes(item.ingredientId) && item.missingQuantity);
  return <div className="recipe-detail">
    <Link className="back-link" to="/recipes"><ChevronLeft size={17}/>К каталогу</Link>
    <div className="recipe-layout">
      <article className="recipe-article">
        <Image recipe={details} className="recipe-cover"/>
        <p className="recipe-kicker">{details.category} · {details.cuisine}</p>
        <h1>{details.title}</h1>
        <p className="recipe-intro">{details.description}</p>
        <div className="recipe-facts"><span><Clock3 size={17}/>{details.cookingTimeMinutes} мин.</span><span>{({ Easy: 'Лёгкий', Medium: 'Средний', Hard: 'Сложный' } as Record<string, string>)[details.difficulty] ?? details.difficulty}</span><span>{servings} порц.</span>
          {session && <button className="quiet-button" aria-pressed={saved} disabled={favorites.isPending || favorite.isPending} onClick={() => favorite.mutate()}><Heart size={17} fill={saved ? 'currentColor' : 'none'}/>{saved ? 'В избранном' : 'В избранное'}</button>}</div>
        {favorite.error && <Problem error={favorite.error} compact/>}
      </article>
        <section className="preparation preparation-wide" aria-labelledby="preparation-title">
          <div className="section-heading"><div><p className="eyebrow">Пошагово</p><h2 id="preparation-title">Приготовление</h2></div><button className="quiet-button" onClick={() => setStep(0)}>С начала</button></div>
          {details.steps?.length ? <>
            <ol className="step-list">{details.steps.map((item, index) => <li key={item.number} className={index === step ? 'active' : index < step ? 'done' : ''}>
              <button onClick={() => setStep(index)} aria-current={index === step ? 'step' : undefined}>{index < step ? <Check size={15}/> : item.number}</button>
              <span>{item.instruction}</span>
            </li>)}</ol>
            {currentStep && <div className="cooking-mode"><p><b>Шаг {currentStep.number}</b>{currentStep.instruction}</p>{currentStep.durationSeconds && <div className="step-timer"><TimerReset size={18}/><b>{Math.floor((timer ?? currentStep.durationSeconds) / 60)}:{String((timer ?? currentStep.durationSeconds) % 60).padStart(2, '0')}</b><button onClick={() => setTimer(timer ? undefined : currentStep.durationSeconds)}>{timer ? 'Остановить' : 'Запустить таймер'}</button></div>}<div><button className="quiet-button" disabled={step === 0} onClick={() => setStep(step - 1)}>Назад</button><button className="outline-button" disabled={step === (details.steps?.length ?? 1) - 1} onClick={() => setStep(step + 1)}>Следующий <ChevronRight size={16}/></button></div></div>}
          </> : <p className="empty-copy">Шаги приготовления пока не добавлены.</p>}
        </section>
      <aside className="cook-panel">
        <div className="servings-panel"><span>Количество порций</span><div><button aria-label="Уменьшить порции" onClick={() => setServings(Math.max(1, (servings || 1) - 1))}>−</button><b>{servings}</b><button aria-label="Увеличить порции" onClick={() => setServings(Math.min(100, (servings || 1) + 1))}>+</button></div></div>
        <div className={`match-summary ${evaluated?.canCook ? 'ready' : ''}`}><b>{Math.round(evaluated?.matchPercentage ?? 0)}%</b><span>{evaluated?.canCook ? 'Можно приготовить сейчас' : 'Проверьте недостающие продукты'}</span><i><em style={{ width: `${evaluated?.matchPercentage ?? 0}%` }}/></i></div>
        {match.isLoading ? <p className="muted">Считаем наличие продуктов…</p> : <p className="reason-copy">{evaluated?.reason}</p>}
        <h2>Ингредиенты</h2>
        <ul className="ingredient-list">{ingredients.map(item => <li key={item.ingredientId}><label>{item.isOptional ? <input type="checkbox" checked={optionalIds.includes(item.ingredientId)} onChange={event => setOptionalIds(ids => event.target.checked ? [...ids, item.ingredientId] : ids.filter(value => value !== item.ingredientId))}/> : null}<span>{item.name}{item.isOptional && ' · по желанию'}{substitutionText(item) ? <small className="substitution-note">Используем замену: {substitutionText(item)}</small> : null}</span></label><b className={item.missingQuantity ? 'missing' : ''}>{formatNumber(item.quantity)} {units[item.unit] || item.unit}{item.missingQuantity ? <small>не хватает {formatNumber(item.missingQuantity)}</small> : null}</b></li>)}</ul>
        {evaluated?.expiringIngredients?.length ? <p className="expiry-note">Используйте скорее: {evaluated.expiringIngredients.join(', ')}.</p> : null}
        {evaluated?.excludedOptionalIngredients?.length ? <p className="muted">По настройкам исключено: {evaluated.excludedOptionalIngredients.join(', ')}.</p> : null}
        {session ? <><button className="primary-action" disabled={!canDeduct || cook.isPending} onClick={() => setConfirmCook(true)}><PackageCheck size={18}/>Приготовить и списать продукты</button>
          <button className="secondary-action" disabled={shopping.isPending || !evaluated?.missingIngredients?.length} onClick={() => shopping.mutate()}><ShoppingBag size={18}/>Добавить недостающее в покупки</button></>
          : <Link className="secondary-action" to="/login">Войти для покупок и списания</Link>}
        {shopping.error || cook.error || match.error ? <Problem compact error={shopping.error || cook.error || match.error}/> : null}
      </aside>
    </div>
    {confirmCook ? <div className="confirm-layer" role="dialog" aria-modal="true" aria-labelledby="cook-confirm-title"><div className="confirm-card"><h2 id="cook-confirm-title">Списать продукты?</h2><p>Будут использованы непросроченные партии с ближайшим сроком годности.</p><ul>{ingredients.filter(item => !item.isOptional || optionalIds.includes(item.ingredientId)).map(item => <li key={item.ingredientId}><span>{item.name}{substitutionText(item) ? <small className="substitution-note">Замена: {substitutionText(item)}</small> : null}</span><b>{formatNumber(item.quantity)} {units[item.unit]}</b></li>)}</ul><div><button className="quiet-button" onClick={() => setConfirmCook(false)} disabled={cook.isPending}>Отмена</button><button className="primary-action" onClick={() => cook.mutate()} disabled={!canDeduct || cook.isPending}>{cook.isPending ? 'Списываем…' : 'Подтвердить списание'}</button></div>{cook.error && <Problem compact error={cook.error}/>}</div></div> : null}
  </div>;
}

export function ShoppingPage() {
  const cache = useQueryClient();
  const [search, setSearch] = useState('');
  const [ingredient, setIngredient] = useState<Ingredient>();
  const [quantity, setQuantity] = useState(1);
  const [selected, setSelected] = useState<string[]>([]);
  const [transfer, setTransfer] = useState(false);
  const [confirmed, setConfirmed] = useState<Record<string, { quantity: string; expires: string }>>({});
  const [edit, setEdit] = useState<{ item: ShoppingItem; quantity: string }>();
  const [purchaseMessage, setPurchaseMessage] = useState<string>();
  const items = useQuery({ queryKey: ['shopping'], queryFn: () => api.get<ShoppingItem[]>('/shopping-list') });
  const matches = useQuery({ queryKey: ['ingredients', search], queryFn: () => client.ingredients(search) as Promise<Ingredient[]>, enabled: search.length > 1 && !ingredient });
  const recipes = useQuery({ queryKey: ['shopping-recipes'], queryFn: () => api.get<Catalog>('/recipes?pageSize=100') });
  const [chosenRecipes, setChosenRecipes] = useState<string[]>([]);
  const add = useMutation({ mutationFn: () => api.post('/shopping-list', { ingredientId: ingredient?.id, quantity, unit: ingredient?.baseUnit }), onSuccess: () => { cache.invalidateQueries({ queryKey: ['shopping'] }); setIngredient(undefined); setSearch(''); setQuantity(1); } });
  const update = useMutation({
    mutationFn: ({ id, isCompleted }: { id: string; isCompleted: boolean }) => api.put(`/shopping-list/${id}`, { isCompleted }),
    onMutate: async ({ id, isCompleted }) => {
      setPurchaseMessage(undefined);
      await cache.cancelQueries({ queryKey: ['shopping'] });
      const before = cache.getQueryData<ShoppingItem[]>(['shopping']);
      cache.setQueryData<ShoppingItem[]>(['shopping'], list => isCompleted
        ? list?.filter(item => item.id !== id)
        : list?.map(item => item.id === id ? { ...item, isCompleted } : item));
      return before;
    },
    onError: (_error, _input, before) => cache.setQueryData(['shopping'], before),
    onSuccess: (_result, { isCompleted }) => {
      if (isCompleted) setPurchaseMessage('Покупка добавлена в холодильник.');
      ['shopping', 'fridge', 'recommendations', 'home-recipes', 'recipes', 'favorites', 'match'].forEach(key => cache.invalidateQueries({ queryKey: [key] }));
    },
    onSettled: () => cache.invalidateQueries({ queryKey: ['shopping'] }),
  });
  const remove = useMutation({ mutationFn: (id: string) => api.del(`/shopping-list/${id}`), onSuccess: () => cache.invalidateQueries({ queryKey: ['shopping'] }) });
  const clear = useMutation({ mutationFn: () => api.del('/shopping-list/completed'), onSuccess: () => { setSelected([]); cache.invalidateQueries({ queryKey: ['shopping'] }); } });
  const saveQuantity = useMutation({ mutationFn: ({ item, quantity }: { item: ShoppingItem; quantity: string }) => api.put(`/shopping-list/${item.id}`, { quantity: Number(quantity), unit: item.unit }),
    onSuccess: () => { setEdit(undefined); cache.invalidateQueries({ queryKey: ['shopping'] }); } });
  const fromRecipes = useMutation({ mutationFn: () => api.post('/shopping-list/from-recipes', { recipeIds: chosenRecipes }), onSuccess: () => { cache.invalidateQueries({ queryKey: ['shopping'] }); setChosenRecipes([]); } });
  const transferItems = useMutation({ mutationFn: () => api.post('/shopping-list/transfer-to-fridge', { confirmed: true,
    items: Object.entries(confirmed).map(([itemId, values]) => ({ itemId, quantity: Number(values.quantity), expirationDate: values.expires || null })) }),
  onSuccess: () => { ['shopping', 'fridge', 'recommendations', 'home-recipes', 'recipes', 'favorites', 'match'].forEach(key => cache.invalidateQueries({ queryKey: [key] })); setSelected([]); setTransfer(false); } });
  const list = items.data ?? [];
  const completed = list.filter(item => item.isCompleted);
  const checked = completed.filter(item => selected.includes(item.id));
  const categories = [...new Set(list.map(item => item.category))];
  const toggle = (id: string) => setSelected(value => value.includes(id) ? value.filter(item => item !== id) : [...value, id]);

  return <div className="shopping-page">
    <header className="feature-heading"><div><h1>Список покупок</h1><p>Отметьте продукт, когда купили его. Он сразу появится в холодильнике.</p></div></header>
    <div className="shopping-layout"><section className="shopping-main">
      <form className="manual-add" onSubmit={(event: FormEvent) => { event.preventDefault(); if (ingredient) add.mutate(); }}><label>Продукт<input value={ingredient?.name ?? search} onChange={event => { setIngredient(undefined); setSearch(event.target.value); }} placeholder="Начните вводить название" required/>{matches.data?.length ? <span className="choice-menu">{matches.data.map(item => <button type="button" key={item.id} onClick={() => { setIngredient(item); setSearch(''); }}>{item.name}<small>{item.category}</small></button>)}</span> : null}</label><label>Количество<input type="number" min="0.001" step="0.001" value={quantity} onChange={event => setQuantity(Number(event.target.value))}/></label><button className="primary-action" disabled={!ingredient || add.isPending}><Plus size={18}/>Добавить</button></form>
      {purchaseMessage && <p className="purchase-success" role="status"><Check size={17}/>{purchaseMessage}</p>}
      {(add.error || update.error || remove.error || clear.error) && <Problem compact error={add.error || update.error || remove.error || clear.error}/>}
      {items.isLoading ? <div className="feature-loading">Загружаем список…</div> : items.error ? <><Problem error={items.error}/><button className="quiet-button" onClick={() => items.refetch()}>Повторить</button></>
      : list.length ? <div className="shopping-items shopping-categories">{categories.map(category => <section key={category}><h2>{category}</h2>
        {list.filter(item => item.category === category).map(item => <article key={item.id} className={item.isCompleted ? 'completed' : ''}>
          <label><input type="checkbox" checked={item.isCompleted} onChange={() => update.mutate({ id: item.id, isCompleted: !item.isCompleted })}/><span><b>{item.name}</b></span></label>
          <button type="button" className="quantity-edit" aria-label={`Изменить количество ${item.name}`} onClick={() => setEdit({ item, quantity: String(item.quantity) })}>{formatNumber(item.quantity)} {units[item.unit] || item.unit}</button>
          {item.isCompleted && <button className={`pick-button ${selected.includes(item.id) ? 'selected' : ''}`} onClick={() => toggle(item.id)}>{selected.includes(item.id) ? 'Выбрано' : 'Перенести'}</button>}
          <button className="icon-button danger" aria-label={`Удалить ${item.name}`} onClick={() => remove.mutate(item.id)}><Trash2 size={17}/></button>
        </article>)}
      </section>)}</div> : <div className="feature-empty"><ShoppingBag/><h2>Список пока пуст</h2><p>Выберите рецепты справа или добавьте продукт вручную.</p></div>}
      <div className="shopping-actions">{checked.length > 0 && <button className="primary-action" onClick={() => {
        setConfirmed(Object.fromEntries(checked.map(item => [item.id, { quantity: String(item.quantity), expires: '' }])));
        setTransfer(true);
      }}><PackageCheck size={18}/>Перенести выбранное в холодильник</button>}
      {completed.length > 0 && <button className="quiet-button" disabled={clear.isPending} onClick={() => { if (window.confirm('Очистить купленные позиции?')) clear.mutate(); }}>Очистить купленные</button>}</div>
    </section><aside className="recipe-picker"><h2>Из рецептов</h2><p>Сначала суммируем потребность, затем вычтем остатки холодильника.</p><div>{recipes.data?.items.map(recipe => <label key={recipe.id}><input type="checkbox" checked={chosenRecipes.includes(recipe.id)} onChange={() => setChosenRecipes(value => value.includes(recipe.id) ? value.filter(id => id !== recipe.id) : [...value, recipe.id])}/><span>{recipe.title}<small>{recipe.cookingTimeMinutes} мин. · {recipe.servings} порц.</small></span></label>)}</div><button className="secondary-action" disabled={!chosenRecipes.length || fromRecipes.isPending} onClick={() => fromRecipes.mutate()}><ListPlus size={18}/>Добавить недостающее</button>{fromRecipes.error ? <Problem compact error={fromRecipes.error}/> : null}</aside></div>
    {transfer && <div className="confirm-layer" role="dialog" aria-modal="true" aria-labelledby="transfer-title"><form className="confirm-card" onSubmit={event => { event.preventDefault(); transferItems.mutate(); }}><h2 id="transfer-title">Перенести покупки в холодильник</h2>
      {checked.map(item => confirmed[item.id] && <fieldset className="transfer-row" key={item.id}><legend>{item.name}</legend><div className="two">
        <label>Количество, {units[item.unit]}<input type="number" min="0.001" step="0.001" required value={confirmed[item.id].quantity}
          onChange={event => setConfirmed(values => ({ ...values, [item.id]: { ...values[item.id], quantity: event.target.value } }))}/></label>
        <label>Годен до<input type="date" value={confirmed[item.id].expires}
          onChange={event => setConfirmed(values => ({ ...values, [item.id]: { ...values[item.id], expires: event.target.value } }))}/></label>
      </div></fieldset>)}
      <div><button type="button" className="quiet-button" onClick={() => setTransfer(false)}>Отмена</button><button className="primary-action" disabled={transferItems.isPending}>Подтвердить перенос</button></div>
      {transferItems.error && <Problem compact error={transferItems.error}/>}</form></div>}
    {edit && <div className="confirm-layer" role="dialog" aria-modal="true" aria-label="Количество покупки"><form className="confirm-card" onSubmit={event => { event.preventDefault(); saveQuantity.mutate(edit); }}>
      <h2>{edit.item.name}</h2><label>Количество, {units[edit.item.unit]}<input type="number" min="0.001" step="0.001" required autoFocus value={edit.quantity}
        onChange={event => setEdit({ ...edit, quantity: event.target.value })}/></label>
      <div><button type="button" className="quiet-button" onClick={() => setEdit(undefined)}>Отмена</button><button className="primary-action" disabled={saveQuantity.isPending}>Сохранить</button></div>
      {saveQuantity.error && <Problem compact error={saveQuantity.error}/>}</form></div>}
  </div>;
}

export function FavoritesPage() {
  const favorites = useQuery({ queryKey: ['favorites'], queryFn: client.favorites });
  const [query, setQuery] = useState('');
  const [category, setCategory] = useState('');
  const items = favorites.data ?? [];
  const categories = [...new Set(items.map(item => item.category))];
  const filtered = items.filter(item => (!category || item.category === category)
    && item.title.toLocaleLowerCase('ru').includes(query.trim().toLocaleLowerCase('ru')));
  return <div className="collection-page">
    <header className="feature-heading"><div><h1>Избранные рецепты</h1><p>Соответствие обновляется по текущему содержимому холодильника.</p></div></header>
    {items.length > 0 && <div className="catalog-fields favorites-filters">
      <label>Поиск в избранном<input type="search" value={query} onChange={event => setQuery(event.target.value)} placeholder="Название блюда"/></label>
      <label>Категория<select value={category} onChange={event => setCategory(event.target.value)}><option value="">Все категории</option>
        {categories.map(name => <option key={name}>{name}</option>)}</select></label>
    </div>}
    {favorites.isPending ? <div className="feature-loading">Загружаем избранное…</div> : favorites.error ? <><Problem error={favorites.error}/><button className="quiet-button" onClick={() => favorites.refetch()}>Повторить</button></>
      : filtered.length ? <div className="recipe-grid">{filtered.map(item => <RecipeCard key={item.id} recipe={item}/>)}</div>
      : <div className="feature-empty"><Heart/><h2>{items.length ? 'Ничего не найдено' : 'В избранном пока пусто'}</h2>
        {items.length ? <button className="quiet-button" onClick={() => { setQuery(''); setCategory(''); }}>Сбросить фильтры</button>
          : <Link className="primary-action" to="/recipes">Открыть каталог</Link>}
      </div>}
  </div>;
}

export function HistoryPage() {
  const history = useQuery({ queryKey: ['history'], queryFn: () => api.get<History[]>('/history') });
  return <div className="history-page"><header className="feature-heading"><div><p className="eyebrow">Ваш опыт</p><h1>История приготовления</h1><p>Сохраняем состав блюда на момент приготовления.</p></div></header>{history.isLoading ? <div className="feature-loading">Загружаем историю…</div> : history.data?.length ? <div className="history-list">{history.data.map(entry => <article key={entry.id}><div className="history-date"><b>{new Date(entry.cookedAt).toLocaleDateString('ru-RU', { day: 'numeric', month: 'short' })}</b><small>{new Date(entry.cookedAt).toLocaleTimeString('ru-RU', { hour: '2-digit', minute: '2-digit' })}</small></div><div><h2>{entry.recipeTitle}</h2><p>{entry.servings} порц. · {entry.productsDeducted ? 'Продукты списаны' : 'Без списания'}</p><details><summary>Использованные ингредиенты</summary><ul>{entry.items.map(item => <li key={item.ingredientId}>{item.ingredientName}<b>{formatNumber(item.quantity)} {units[item.unit] || item.unit}</b></li>)}</ul></details></div><Link to={`/recipes/${entry.recipeId}`}>Повторить</Link></article>)}</div> : <div className="feature-empty"><UtensilsCrossed/><h2>Вы ещё ничего не готовили</h2><p>После завершения рецепта здесь появится история и использованные ингредиенты.</p><Link className="primary-action" to="/recommendations">Посмотреть подборки</Link></div>}</div>;
}
