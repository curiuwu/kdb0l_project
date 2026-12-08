import { useState } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import { useQuery } from '@tanstack/react-query';
import { BookOpen, Check, Sparkles } from 'lucide-react';
import { client, messageOf, type Recipe } from './api';
import { readGuest, RecipeCard, useSession } from './Workspace';

const groups = [
  ['', 'Все рецепты'], ['ready', 'Можно приготовить сейчас'], ['almost', 'Почти всё есть'],
  ['expiring', 'Используйте продукты скорее'], ['quick', 'Быстрые рецепты'], ['partial', 'Другие подходящие'],
];

function RecipeResults({ items, loading, error, retry }: { items: Recipe[]; loading: boolean; error: unknown; retry: () => void }) {
  if (loading) return <div className="loading" role="status">Загружаем рецепты…</div>;
  if (error) return <div className="error" role="alert">{messageOf(error)} <button className="text-button" onClick={retry}>Повторить</button></div>;
  if (!items.length) return <div className="empty"><BookOpen size={35}/><h2>Подходящих рецептов нет</h2><p>Попробуйте изменить фильтры.</p></div>;
  return <div className="recipe-grid">{items.map(item => <RecipeCard key={item.id} recipe={item}/>)}</div>;
}

export function Recommendations() {
  const account = useSession();
  const [params, setParams] = useSearchParams();
  const [guest] = useState(readGuest);
  const [sorting, setSorting] = useState('rank');
  const [ready, setReady] = useState(false);
  const group = params.get('group') ?? '';
  const recommendations = useQuery({ queryKey: ['recommendations', account.data?.id, guest],
    queryFn: () => account.data ? client.recommendations() : client.preview(guest), enabled: !account.isPending && !account.error });
  const visible = (recommendations.data ?? []).filter(item => (!group || item.groups?.includes(group)) && (!ready || item.canCook));
  if (sorting === 'time') visible.sort((a, b) => a.cookingTimeMinutes - b.cookingTimeMinutes || a.title.localeCompare(b.title, 'ru'));
  if (sorting === 'match') visible.sort((a, b) => (b.matchPercentage ?? 0) - (a.matchPercentage ?? 0));

  return <>
    <section className="page-head"><div><h1>Рекомендации</h1><p>Блюда с учётом запасов, количества продуктов и сроков годности.</p></div><Link className="button ghost" to="/fridge">Мой холодильник</Link></section>
    <div className="workspace-chips" aria-label="Группы рекомендаций">{groups.map(([id, name]) => <button key={id}
      className={id === group ? 'selected' : ''} aria-pressed={id === group} onClick={() => setParams(id ? { group: id } : {})}>{name}</button>)}</div>
    <div className="inventory-summary"><span>{visible.length} рецептов</span>
      <label className="inline-check"><input type="checkbox" checked={ready} onChange={event => setReady(event.target.checked)}/> Только доступные</label>
      <label>Сортировка <select value={sorting} onChange={event => setSorting(event.target.value)}><option value="rank">По рекомендации</option><option value="match">По совпадению</option><option value="time">По времени</option></select></label>
    </div>
    {!account.isPending && !account.data && guest.length === 0 && <div className="notice"><Sparkles size={18}/> Добавьте продукты в холодильник, чтобы рассчитать совпадение.</div>}
    <RecipeResults items={visible} loading={account.isPending || recommendations.isFetching && !recommendations.data}
      error={account.error ?? recommendations.error} retry={() => account.error ? account.refetch() : recommendations.refetch()}/>
  </>;
}

type Filters = { category: string; cuisine: string; difficulty: string; maxTime: string; minMatch: string; maxMissing: string;
  diet: string; sort: string; canCook: boolean; expiring: boolean };
const emptyFilters: Filters = { category: '', cuisine: '', difficulty: '', maxTime: '', minMatch: '', maxMissing: '', diet: '', sort: 'featured', canCook: false, expiring: false };
const pageSize = 12;

export function Recipes() {
  const [params, setParams] = useSearchParams();
  const account = useSession();
  const [guest] = useState(readGuest);
  const [filters, setFilters] = useState(emptyFilters);
  const search = params.get('q') ?? '';
  const page = Math.max(1, Number(params.get('page')) || 1);
  const categories = useQuery({ queryKey: ['recipe-categories'], queryFn: client.categories });
  const preview = useQuery({ queryKey: ['recommendations', undefined, guest], queryFn: () => client.preview(guest),
    enabled: !account.isPending && !account.data && guest.length > 0 });
  const usesPreview = !account.data && guest.length > 0;
  const catalog = useQuery({ queryKey: ['recipes', account.data?.id, search, filters, page, usesPreview], queryFn: () => client.recipes({
    search, category: filters.category || undefined, cuisine: filters.cuisine || undefined,
    difficulty: filters.difficulty || undefined, maxTime: filters.maxTime || undefined, diet: filters.diet || undefined,
    minMatch: !usesPreview && filters.minMatch ? filters.minMatch : undefined,
    maxMissing: !usesPreview && filters.maxMissing ? filters.maxMissing : undefined,
    canCook: !usesPreview && filters.canCook || undefined, expiring: !usesPreview && filters.expiring || undefined,
    sort: usesPreview && filters.sort === 'match' ? 'featured' : filters.sort,
    page: usesPreview ? 1 : page, pageSize: usesPreview ? 100 : pageSize,
  }) });
  const byId = new Map(preview.data?.map(item => [item.id, item]));
  const filtered = (catalog.data?.items ?? []).map(item => byId.get(item.id) ?? item).filter(item => !usesPreview
    || ((!filters.canCook || item.canCook) && (!filters.expiring || (item.expiringIngredients?.length ?? 0) > 0)
      && (!filters.minMatch || (item.matchPercentage ?? 0) >= Number(filters.minMatch))
      && (!filters.maxMissing || (item.missingIngredients?.length ?? Infinity) <= Number(filters.maxMissing))));
  if (usesPreview && filters.sort === 'match') filtered.sort((a, b) => (b.matchPercentage ?? 0) - (a.matchPercentage ?? 0));
  const total = usesPreview ? filtered.length : catalog.data?.total ?? 0;
  const pages = Math.max(1, Math.ceil(total / pageSize));
  const items = usesPreview ? filtered.slice((page - 1) * pageSize, page * pageSize) : filtered;

  function filter<K extends keyof Filters>(key: K, value: Filters[K]) {
    setFilters(current => ({ ...current, [key]: value }));
    if (page > 1) setParams(current => { const next = new URLSearchParams(current); next.delete('page'); return next; });
  }
  function changePage(nextPage: number) {
    setParams(current => { const next = new URLSearchParams(current); next.set('page', String(nextPage)); return next; });
    window.scrollTo({ top: 0 });
  }

  return <>
    <section className="page-head"><div><h1>Каталог рецептов</h1><p>Найдите рецепт по названию, категории или наличию продуктов.</p></div></section>
    <div className="workspace-chips" aria-label="Категории блюд">
      <button className={!filters.category ? 'selected' : ''} aria-pressed={!filters.category} onClick={() => filter('category', '')}>Все</button>
      {(categories.data ?? []).map(item => <button key={item.id} className={filters.category === item.slug ? 'selected' : ''}
        aria-pressed={filters.category === item.slug} onClick={() => filter('category', item.slug)}>{item.name}</button>)}
      <button className={filters.canCook ? 'selected' : ''} aria-pressed={filters.canCook} onClick={() => filter('canCook', !filters.canCook)}><Check size={17}/> Всё есть дома</button>
    </div>
    <details className="catalog-filters"><summary>Фильтры и сортировка</summary><div className="catalog-fields">
      <label>Кухня<input value={filters.cuisine} onChange={event => filter('cuisine', event.target.value)} placeholder="Например, Итальянская"/></label>
      <label>Сложность<select value={filters.difficulty} onChange={event => filter('difficulty', event.target.value)}><option value="">Любая</option><option value="Easy">Лёгкая</option><option value="Medium">Средняя</option><option value="Hard">Сложная</option></select></label>
      <label>Время до, мин<input type="number" min="1" max="1440" value={filters.maxTime} onChange={event => filter('maxTime', event.target.value)}/></label>
      <label>Совпадение от, %<input type="number" min="0" max="100" value={filters.minMatch} onChange={event => filter('minMatch', event.target.value)}/></label>
      <label>Не хватает не более<input type="number" min="0" max="100" value={filters.maxMissing} onChange={event => filter('maxMissing', event.target.value)}/></label>
      <label>Тип питания<select value={filters.diet} onChange={event => filter('diet', event.target.value)}><option value="">Любой</option><option value="vegetarian">Вегетарианское</option><option value="vegan">Веганское</option>{account.data && <option value="preferences">Из профиля</option>}</select></label>
      <label>Сортировка<select value={filters.sort} onChange={event => filter('sort', event.target.value)}><option value="featured">По умолчанию</option><option value="title">По названию</option><option value="time">По времени</option><option value="match">По совпадению</option></select></label>
      <label className="inline-check"><input type="checkbox" checked={filters.expiring} onChange={event => filter('expiring', event.target.checked)}/> С истекающим сроком</label>
    </div></details>
    {search && <p className="catalog-count">Поиск по «{search}» · {total} рецептов</p>}
    <RecipeResults items={items} loading={catalog.isPending || (usesPreview && preview.isPending)} error={catalog.error ?? preview.error}
      retry={() => catalog.error ? catalog.refetch() : preview.refetch()}/>
    {pages > 1 && <div className="pagination" aria-label="Страницы каталога"><button className="button ghost" disabled={page <= 1} onClick={() => changePage(page - 1)}>Назад</button>
      <span>{page} из {pages}</span><button className="button ghost" disabled={page >= pages} onClick={() => changePage(page + 1)}>Дальше</button></div>}
  </>;
}
