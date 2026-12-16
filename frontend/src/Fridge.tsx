import { useEffect, useRef, useState } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { ChefHat, Leaf, Pencil, Plus, Refrigerator, Trash2, X } from 'lucide-react';
import { client, type FridgeItem, type Ingredient, messageOf, type Unit } from './api';
import { guestKey, readGuest, unitName, useSession } from './Workspace';

const statusNames: Record<string, string> = {
  Expired: 'Просрочен', Soon: 'Скоро истекает', TodayOrTomorrow: 'Истекает сегодня или завтра',
  Fresh: 'В пределах срока', Unknown: 'Срок не указан',
};

export function localStatus(expirationDate?: string) {
  if (!expirationDate) return 'Unknown';
  const today = new Date();
  const until = new Date(`${expirationDate}T00:00:00`);
  const calendarDay = (date: Date) => Date.UTC(date.getFullYear(), date.getMonth(), date.getDate());
  const days = (calendarDay(until) - calendarDay(today)) / 86_400_000;
  return days < 0 ? 'Expired' : days <= 1 ? 'TodayOrTomorrow' : days <= 3 ? 'Soon' : 'Fresh';
}

function Expiry({ item }: { item: FridgeItem }) {
  const name = statusNames[item.status] ?? statusNames[localStatus(item.expirationDate)];
  const date = item.expirationDate ? new Intl.DateTimeFormat('ru-RU', { day: 'numeric', month: 'long' })
    .format(new Date(`${item.expirationDate}T12:00:00`)) : null;
  return <span className={`expiry-pill expiry-${item.status}`} title={name} aria-label={`${name}${date ? `, ${date}` : ''}`}>
    {item.status === 'Expired' ? name : date || name}
  </span>;
}

export default function Fridge() {
  const account = useSession();
  const session = account.data;
  const cache = useQueryClient();
  const [params, setParams] = useSearchParams();
  const [guest, setGuest] = useState(readGuest);
  const [editor, setEditor] = useState<{ item?: FridgeItem; ingredient?: Ingredient; lookupError?: string } | null>(null);
  const [category, setCategory] = useState('');
  const [sort, setSort] = useState('expiry');
  const fridge = useQuery({ queryKey: ['fridge'], queryFn: client.fridge, enabled: !!session });
  const items = session ? fridge.data ?? [] : guest.map(item => ({ ...item, status: localStatus(item.expirationDate) }));
  const normalize = (value: string) => value.toLocaleLowerCase('ru').replaceAll('ё', 'е').trim();
  const stockQuery = params.get('q') ?? '';
  const search = normalize(stockQuery);
  const openAdd = params.get('add') === '1';
  const ingredientId = openAdd ? params.get('ingredientId') ?? '' : '';
  const preset = useQuery({
    queryKey: ['ingredient', ingredientId],
    queryFn: ({ signal }) => client.ingredient(ingredientId, signal),
    enabled: !!ingredientId && !account.isPending && !account.error,
    retry: false,
  });
  const filterExpiring = params.get('filter') === 'expiring';
  const categories = [...new Set(items.map(item => item.category))].sort((a, b) => a.localeCompare(b, 'ru'));
  const visible = items.filter(item => (!filterExpiring || ['Soon', 'TodayOrTomorrow'].includes(item.status))
    && (!category || item.category === category)
    && (normalize(item.name).includes(search) || normalize(item.category).includes(search))).sort((a, b) => {
      if (sort === 'name') return a.name.localeCompare(b.name, 'ru');
      if (sort === 'added') return b.createdAt.localeCompare(a.createdAt);
      return (a.expirationDate ?? '9999').localeCompare(b.expirationDate ?? '9999');
    });

  useEffect(() => {
    if (!openAdd || account.isPending || account.error || (ingredientId && preset.isPending)) return;
    setEditor({
      ingredient: preset.data,
      lookupError: preset.error ? messageOf(preset.error) : undefined,
    });
    setParams(previous => {
      const next = new URLSearchParams(previous);
      next.delete('add');
      next.delete('ingredientId');
      return next;
    }, { replace: true });
  }, [openAdd, ingredientId, account.isPending, account.error, preset.isPending, preset.data, preset.error, setParams]);

  function store(items: FridgeItem[]) {
    localStorage.setItem(guestKey, JSON.stringify(items));
    setGuest(items);
  }
  function clearFilter() {
    setCategory('');
    setParams(previous => { const next = new URLSearchParams(previous); next.delete('filter'); return next; });
  }
  async function refreshFridge() {
    await Promise.all(['fridge', 'recommendations', 'home-recipes', 'recipes', 'favorites', 'match']
      .map(key => cache.invalidateQueries({ queryKey: [key] })));
  }
  const remove = useMutation({ mutationFn: client.deleteFridge, onSuccess: refreshFridge });
  const importGuest = useMutation({ mutationFn: () => client.importFridge(guest.map(({ ingredientId, quantity, unit, expirationDate }) => ({ ingredientId, quantity, unit, expirationDate }))),
    onSuccess: async () => { store([]); await refreshFridge(); } });

  return <>
    <section className="page-head"><div><h1>Мой холодильник</h1><p>Проверяйте запасы и сроки годности продуктов.</p></div></section>
    {!account.isPending && !session && !account.error && <div className="notice">Гостевой холодильник хранится на этом устройстве. <Link className="text-link" to="/login">Войти в аккаунт</Link></div>}
    {session && guest.length > 0 && <div className="notice">Гостевые партии можно перенести в аккаунт.
      <button className="text-button" onClick={() => importGuest.mutate()} disabled={importGuest.isPending}>Перенести продукты</button>
    </div>}
    <div className="inventory-controls">
      <div className="workspace-chips" aria-label="Категории запасов">
        <button aria-pressed={!category && !filterExpiring} className={!category && !filterExpiring ? 'selected' : ''} onClick={clearFilter}>Все</button>
        <button aria-pressed={filterExpiring} className={filterExpiring ? 'selected' : ''} onClick={() => {
          setCategory('');
          setParams(previous => { const next = new URLSearchParams(previous); next.set('filter', 'expiring'); return next; });
        }}>Истекает срок</button>
        {categories.map(name => <button key={name} aria-pressed={category === name && !filterExpiring} className={category === name && !filterExpiring ? 'selected' : ''}
          onClick={() => { clearFilter(); setCategory(name); }}>{name}</button>)}
      </div>
      <button className="button" disabled={account.isPending || !!account.error} onClick={() => setEditor({})}><Plus size={19}/>Добавить продукт</button>
    </div>
    <div className="inventory-summary"><span>{visible.length} из {items.length} партий</span>
      <label className="stock-search">Поиск по запасам<input type="search" value={stockQuery}
        onChange={event => {
          const value = event.target.value;
          setParams(previous => {
            const next = new URLSearchParams(previous);
            if (value) next.set('q', value);
            else next.delete('q');
            return next;
          }, { replace: true });
        }}/></label>
      <label>Сортировка <select value={sort} onChange={event => setSort(event.target.value)}><option value="expiry">По сроку годности</option><option value="name">По названию</option><option value="added">По дате добавления</option></select></label>
    </div>
    {ingredientId && !account.error && preset.isPending && <div className="loading" role="status">Загружаем выбранный продукт…</div>}
    {(account.error || fridge.error || remove.error || importGuest.error) && <div className="error" role="alert">
      {messageOf(account.error ?? fridge.error ?? remove.error ?? importGuest.error)}
      {(account.error || fridge.error) && <button className="text-button" onClick={() => account.error ? account.refetch() : fridge.refetch()}>Повторить</button>}
    </div>}
    {account.isPending || (!!session && fridge.isPending) ? <div className="loading" role="status">Загружаем продукты…</div>
      : visible.length > 0 ? <div className="fridge-grid">{visible.map(item => <article className="stock-card" key={item.id}>
        <div className="stock-top"><span className="product-tile"><Leaf size={19}/></span><div><h3>{item.name}</h3>
          <button type="button" className="stock-quantity" aria-label={`Изменить количество ${item.name}`} onClick={() => setEditor({ item })}>{item.quantity} {unitName[item.unit]}</button></div><Expiry item={item}/></div>
        <div className="stock-bottom"><span>{item.category}</span><div>
          <button className="icon" aria-label={`Изменить ${item.name}`} onClick={() => setEditor({ item })}><Pencil size={16}/></button>
          <button className="icon destructive" aria-label={`Удалить ${item.name}`} disabled={remove.isPending} onClick={() => {
            if (!window.confirm(`Удалить «${item.name}»?`)) return;
            if (session) remove.mutate(item.id);
            else store(guest.filter(product => product.id !== item.id));
          }}><Trash2 size={16}/></button>
        </div></div>
      </article>)}</div> : !fridge.error && !account.error && <div className="empty">
        <Refrigerator size={34}/><h2>{items.length ? 'Подходящих партий нет' : 'Холодильник пока пуст'}</h2>
        <p>{items.length ? 'Измените фильтр или поисковый запрос.' : 'Добавьте первый продукт, чтобы подобрать рецепт.'}</p>
        {items.length > 0 ? <button className="button ghost" onClick={() => { setCategory(''); setParams({}); }}>Сбросить фильтры</button>
          : <button className="button" onClick={() => setEditor({})}>Добавить продукт</button>}
      </div>}
    {items.length > 0 && <Link className="button ghost inventory-recommend" to="/recommendations"><ChefHat size={17}/>Что можно приготовить?</Link>}
    {editor && <ProductDialog key={editor.item?.id ?? editor.ingredient?.id ?? 'new'} existing={editor.item}
      initialIngredient={editor.ingredient} lookupError={editor.lookupError} onClose={() => setEditor(null)} authenticated={!!session}
      onGuest={item => store(editor.item ? guest.map(row => row.id === item.id ? item : row) : [...guest, item])}
      onSaved={refreshFridge}/>}
  </>;
}

function ProductDialog({ existing, initialIngredient, lookupError, authenticated, onGuest, onClose, onSaved }: {
  existing?: FridgeItem; initialIngredient?: Ingredient; lookupError?: string; authenticated: boolean;
  onGuest: (item: FridgeItem) => void; onClose: () => void; onSaved: () => Promise<void> }) {
  const dialog = useRef<HTMLDialogElement>(null);
  const [search, setSearch] = useState(existing?.name ?? '');
  const [choice, setChoice] = useState<Ingredient | null>(existing ? { id: existing.ingredientId, name: existing.name, category: existing.category,
    baseUnit: existing.unit === 'kg' ? 'g' : existing.unit === 'l' ? 'ml' : existing.unit } : initialIngredient ?? null);
  const [quantity, setQuantity] = useState(String(existing?.quantity ?? 1));
  const [unit, setUnit] = useState<Unit>(existing?.unit ?? initialIngredient?.baseUnit ?? 'pcs');
  const [expiry, setExpiry] = useState(existing?.expirationDate ?? '');
  const found = useQuery({ queryKey: ['ingredients', search], queryFn: ({ signal }) => client.ingredients(search, signal),
    enabled: search.trim().length > 1 && !choice });
  const options: Unit[] = choice?.baseUnit === 'g' ? ['g', 'kg'] : choice?.baseUnit === 'ml' ? ['ml', 'l'] : ['pcs'];
  useEffect(() => { dialog.current?.showModal(); }, []);
  const save = useMutation({ mutationFn: async () => {
    if (!choice) throw new Error('Выберите продукт из списка.');
    const data = { ingredientId: choice.id, quantity: Number(quantity), unit, expirationDate: expiry || undefined };
    if (!authenticated) {
      onGuest({ ...data, id: existing?.id ?? crypto.randomUUID(), name: choice.name, category: choice.category,
        createdAt: existing?.createdAt ?? new Date().toISOString(), status: localStatus(expiry) });
    } else if (existing) await client.updateFridge(existing.id, data);
    else await client.addFridge(data);
  }, onSuccess: async () => { onClose(); await onSaved(); } });

  return <dialog ref={dialog} className="product-dialog" aria-labelledby="product-dialog-title" onCancel={onClose}>
    <form className="modal" onSubmit={event => { event.preventDefault(); save.mutate(); }}>
      <button type="button" className="icon close" onClick={onClose} aria-label="Закрыть"><X size={21}/></button>
      <h2 id="product-dialog-title">{existing ? 'Изменить продукт' : 'Добавить продукт'}</h2>
      {lookupError && !choice && <p className="error" role="alert">{lookupError} Выберите продукт в списке.</p>}
      <div className="product-lookup"><label>Продукт<input value={choice?.name ?? search} disabled={!!existing}
        onChange={event => { setChoice(null); setSearch(event.target.value); }} placeholder="Начните вводить название" autoFocus={!existing} required/></label>
        {!choice && search.trim().length > 1 && <div className="product-options">
          {found.isFetching ? <p>Ищем продукты…</p> : found.error ? <p role="alert">{messageOf(found.error)}</p>
          : !found.data?.length ? <p>Подходящих продуктов нет.</p> : found.data.map(item => <button type="button" key={item.id}
            onClick={() => { setChoice(item); setUnit(item.baseUnit); }}>{item.name}<small>{item.category}</small></button>)}
        </div>}
      </div>
      <div className="two">
        <label>Количество<input type="number" min="0.001" max="999999999" step="0.001" value={quantity} autoFocus={!!existing} onChange={event => setQuantity(event.target.value)} required/></label>
        <label>Единица измерения<select value={unit} onChange={event => setUnit(event.target.value as Unit)}>{options.map(value => <option key={value} value={value}>{unitName[value]}</option>)}</select></label>
      </div>
      <label>Годен до<input type="date" value={expiry} onChange={event => setExpiry(event.target.value)}/></label>
      {save.error && <div className="error" role="alert">{messageOf(save.error)}</div>}
      <button className="button" disabled={!choice || save.isPending}>{save.isPending ? 'Сохраняем…' : 'Сохранить продукт'}</button>
    </form>
  </dialog>;
}
