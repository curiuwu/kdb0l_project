import { type FormEvent, type KeyboardEvent, type ReactNode, useEffect, useState } from 'react';
import { Link, NavLink, useLocation, useNavigate } from 'react-router-dom';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Bell, BookOpen, Check, ChefHat, Clock3, CookingPot, Heart, History, Home as HomeIcon,
  Leaf, LogIn, LogOut, Plus, Refrigerator, Search, Settings, ShoppingCart, Sparkles, UserRound } from 'lucide-react';
import { client, type FridgeItem, messageOf, type Recipe, type Unit } from './api';
import './search.css';

export const guestKey = 'fridgechef-guest-fridge';
export const unitName: Record<Unit, string> = { g: 'г', kg: 'кг', ml: 'мл', l: 'л', pcs: 'шт.' };

export function readGuest(): FridgeItem[] {
  try {
    const records: unknown = JSON.parse(localStorage.getItem(guestKey) ?? '[]');
    return Array.isArray(records) ? records.filter(rows => rows && typeof rows.ingredientId === 'string') : [];
  } catch { return []; }
}

export const useSession = () => useQuery({ queryKey: ['me'], queryFn: client.me, retry: false });

const workspaceLinks = [
  { path: '/', name: 'Главная', icon: HomeIcon },
  { path: '/fridge', name: 'Мой холодильник', small: 'Запасы', icon: Refrigerator },
  { path: '/recommendations', name: 'Рекомендации', icon: Sparkles },
  { path: '/recipes', name: 'Каталог рецептов', small: 'Рецепты', icon: BookOpen },
  { path: '/shopping-list', name: 'Список покупок', small: 'Покупки', icon: ShoppingCart },
];
const personalLinks = [
  { path: '/favorites', name: 'Избранное', icon: Heart },
  { path: '/history', name: 'История готовки', icon: History },
  { path: '/profile', name: 'Профиль', icon: UserRound },
];
const mobileLinks = [workspaceLinks[0], workspaceLinks[1], workspaceLinks[3], workspaceLinks[4], personalLinks[2]];

function NavItems({ links, mobile = false }: { links: typeof workspaceLinks; mobile?: boolean }) {
  return links.map(({ path, name, small, icon: Icon }) => (
    <NavLink key={path} to={path} end={path === '/'}>
      <Icon aria-hidden="true" size={19}/><span>{mobile ? small ?? name : name}</span>
    </NavLink>
  ));
}

export function Shell({ children }: { children: ReactNode }) {
  const { data: session } = useSession();
  const cache = useQueryClient();
  const navigate = useNavigate();
  const location = useLocation();
  const submittedQuery = location.pathname === '/search' ? new URLSearchParams(location.search).get('q') ?? '' : '';
  const [query, setQuery] = useState('');
  const [debouncedQuery, setDebouncedQuery] = useState('');
  const [searchFocused, setSearchFocused] = useState(false);
  const [activeSuggestion, setActiveSuggestion] = useState(-1);
  const expiring = useQuery({ queryKey: ['fridge', 'expiring'], queryFn: client.expiring, enabled: !!session });
  const suggestions = useQuery({
    queryKey: ['ingredient-search', debouncedQuery],
    queryFn: ({ signal }) => client.ingredients(debouncedQuery, signal),
    enabled: debouncedQuery.length >= 2,
  });
  const logout = useMutation({ mutationFn: client.logout, onSuccess: () => { cache.clear(); navigate('/'); } });
  useEffect(() => {
    setQuery(submittedQuery);
    setSearchFocused(false);
    setActiveSuggestion(-1);
  }, [location.pathname, submittedQuery]);
  useEffect(() => {
    const timer = window.setTimeout(() => setDebouncedQuery(query.trim()), 220);
    return () => window.clearTimeout(timer);
  }, [query]);

  function search(event: FormEvent) {
    event.preventDefault();
    const keyword = query.trim();
    setSearchFocused(false);
    setActiveSuggestion(-1);
    navigate(keyword ? `/search?${new URLSearchParams({ q: keyword })}` : '/search');
  }

  function addIngredient(ingredientId: string) {
    setSearchFocused(false);
    setActiveSuggestion(-1);
    navigate(`/fridge?${new URLSearchParams({ add: '1', ingredientId })}`);
  }

  function onSearchKeyDown(event: KeyboardEvent<HTMLInputElement>) {
    const items = suggestionItems;
    if (event.key === 'Enter' && showSuggestions && items[activeSuggestion]) {
      event.preventDefault();
      addIngredient(items[activeSuggestion].id);
    } else if (event.key === 'Escape' && showSuggestions) {
      event.preventDefault();
      setSearchFocused(false);
      setActiveSuggestion(-1);
    } else if (items.length && event.key === 'ArrowDown') {
      event.preventDefault();
      setSearchFocused(true);
      setActiveSuggestion(current => (current + 1) % items.length);
    } else if (items.length && event.key === 'ArrowUp') {
      event.preventDefault();
      setSearchFocused(true);
      setActiveSuggestion(current => current <= 0 ? items.length - 1 : current - 1);
    }
  }

  const suggestionItems = debouncedQuery === query.trim() ? (suggestions.data ?? []).slice(0, 8) : [];
  const showSuggestions = searchFocused && debouncedQuery.length >= 2 && debouncedQuery === query.trim();

  return <div className="workspace-layout">
    <a className="skip-link" href="#workspace-main">К содержанию</a>
    <aside className="workspace-sidebar">
      <Link className="workspace-brand" to="/" aria-label="Свежий Лист, главная"><span><Leaf size={22}/></span>Свежий Лист</Link>
      <div className="workspace-nav-group">
        <p>Пространство</p><nav className="workspace-nav" aria-label="Основное меню"><NavItems links={workspaceLinks}/></nav>
      </div>
      <div className="workspace-nav-group">
        <p>Личное</p><nav className="workspace-nav" aria-label="Личное меню"><NavItems links={personalLinks}/>
          {session?.roles.some(role => role === 'Admin' || role === 'CatalogEditor') && <NavLink to="/admin"><Settings size={19}/><span>Администрирование</span></NavLink>}
        </nav>
      </div>
      <div className="workspace-note"><Leaf size={18}/><strong>Готовьте без отходов</strong><span>Вкусные идеи из того, что уже есть дома.</span></div>
    </aside>
    <div className="workspace-body">
      <header className="workspace-toolbar">
        <form className="workspace-search" onSubmit={search} role="search" onBlur={event => {
          if (!event.currentTarget.contains(event.relatedTarget)) {
            setSearchFocused(false);
            setActiveSuggestion(-1);
          }
        }}>
          <button type="submit" aria-label="Найти"><Search size={18}/></button>
          <input type="search" role="combobox" aria-label="Поиск продуктов и рецептов" value={query} maxLength={256}
            onChange={event => { setQuery(event.target.value); setSearchFocused(true); setActiveSuggestion(-1); }} onFocus={() => setSearchFocused(true)}
            onKeyDown={onSearchKeyDown} aria-autocomplete="list"
            aria-expanded={showSuggestions} aria-controls={showSuggestions ? 'ingredient-search-suggestions' : undefined}
            aria-activedescendant={showSuggestions && suggestionItems[activeSuggestion] ? `ingredient-suggestion-${activeSuggestion}` : undefined}
            placeholder="Поиск продуктов и рецептов…"/>
          {showSuggestions && <div className="search-suggestions" id="ingredient-search-suggestions" role="listbox" aria-label="Подсказки продуктов">
            {suggestions.isPending ? <p>Ищем продукты…</p>
              : suggestions.error ? <p role="alert">{messageOf(suggestions.error)}</p>
              : suggestionItems.length ? suggestionItems.map((ingredient, index) => <button key={ingredient.id} id={`ingredient-suggestion-${index}`}
                type="button" role="option" tabIndex={-1} aria-selected={activeSuggestion === index} className={activeSuggestion === index ? 'active' : ''}
                onMouseDown={event => event.preventDefault()} onClick={() => addIngredient(ingredient.id)}>
                <strong>{ingredient.name}</strong><small>{ingredient.category}</small>
              </button>) : <p>Продукты не найдены.</p>}
          </div>}
        </form>
        <div className="workspace-account">
          <Link className="workspace-alert" to="/fridge?filter=expiring" aria-label="Сроки годности">
            <Bell size={20}/>{(expiring.data?.length ?? 0) > 0 && <span/>}
          </Link>
          {session ? <details className="workspace-user">
            <summary aria-label="Меню профиля"><span className="workspace-avatar">{session.displayName.trim()[0]?.toLocaleUpperCase('ru') ?? 'С'}</span><strong>{session.displayName}</strong></summary>
            <div className="workspace-user-panel"><Link to="/profile"><UserRound size={17}/> Профиль</Link>
              {session.roles.some(role => role === 'Admin' || role === 'CatalogEditor') && <Link to="/admin"><Settings size={17}/> Администрирование</Link>}
              <button type="button" onClick={() => logout.mutate()} disabled={logout.isPending}><LogOut size={17}/> Выйти</button>
              {logout.error && <p role="alert">{messageOf(logout.error)}</p>}</div>
          </details> : <Link className="button small" to="/login"><LogIn size={17}/> Войти</Link>}
        </div>
      </header>
      <main className="workspace-content" id="workspace-main">{children}</main>
    </div>
    <nav className="workspace-mobile" aria-label="Мобильное меню"><NavItems links={mobileLinks} mobile/></nav>
  </div>;
}

function matchText(recipe: Recipe) {
  if (recipe.canCook) return 'Можно приготовить';
  const missing = recipe.missingIngredients?.map(item => item.name.toLocaleLowerCase('ru')) ?? [];
  if (missing.length) return `Не хватает: ${missing.slice(0, 3).join(', ')}${missing.length > 3 ? ` и ещё ${missing.length - 3}` : ''}`;
  return recipe.reason || recipe.shortDescription || recipe.description;
}

export function RecipeCard({ recipe, matching = true }: { recipe: Recipe; matching?: boolean }) {
  const { data: session } = useSession();
  const cache = useQueryClient();
  const favorites = useQuery({ queryKey: ['favorites'], queryFn: client.favorites, enabled: !!session });
  const liked = favorites.data?.some(item => item.id === recipe.id) ?? false;
  const toggle = useMutation({ mutationFn: () => client.toggleFavorite(recipe.id, liked),
    onSuccess: () => cache.invalidateQueries({ queryKey: ['favorites'] }) });
  const href = `/recipes/${recipe.id}`;
  const matched = matching && typeof recipe.matchPercentage === 'number';

  return <article className="recipe-card compact-recipe">
    <Link className="recipe-picture" to={href} tabIndex={-1} aria-hidden="true">
      {recipe.imageUrl ? <img src={recipe.imageUrl} alt="" loading="lazy"/> : <ChefHat size={42}/>}
    </Link>
    {session ? <button className={`recipe-heart${liked ? ' liked' : ''}`} onClick={() => toggle.mutate()} aria-pressed={liked}
      disabled={toggle.isPending || favorites.isPending} aria-label={`${liked ? 'Убрать из избранного' : 'В избранное'}: ${recipe.title}`}>
      <Heart size={20} fill={liked ? 'currentColor' : 'none'}/>
    </button> : <Link className="recipe-heart" to="/login" aria-label={`Войти, чтобы сохранить ${recipe.title}`}><Heart size={20}/></Link>}
    <div className="compact-recipe-body">
      <div className="compact-recipe-meta">
        {matched && <span className={`match-pill ${recipe.canCook ? 'ready' : 'partial'}`}>
          {recipe.canCook ? <Check size={15}/> : <Sparkles size={15}/>} {recipe.matchPercentage}% совпадение
        </span>}
        <span><Clock3 size={15}/>{recipe.cookingTimeMinutes} мин</span>
        <span className="recipe-extra">{({ Easy: 'Лёгкий', Medium: 'Средний', Hard: 'Сложный' } as Record<string, string>)[recipe.difficulty] ?? recipe.difficulty}</span>
        <span className="recipe-extra">{recipe.servings} порц.</span>
      </div>
      <h3><Link to={href}>{recipe.title}</Link></h3>
      <p>{matched ? matchText(recipe) : recipe.shortDescription || recipe.description}</p>
      {toggle.error && <p role="alert">{messageOf(toggle.error)}</p>}
    </div>
  </article>;
}

const nearExpiry = (item: FridgeItem) => ['Soon', 'TodayOrTomorrow'].includes(item.status)
  || ['Скоро истекает', 'Истекает сегодня или завтра'].includes(item.status);

export function Home() {
  const account = useSession();
  const session = account.data;
  const [guest] = useState(readGuest);
  const catalog = useQuery({ queryKey: ['home-recipes', session?.id],
    queryFn: () => client.recipes({ sort: 'featured', pageSize: 10 }).then(result => result.items) });
  const fridge = useQuery({ queryKey: ['fridge'], queryFn: client.fridge, enabled: !!session });
  const expiring = useQuery({ queryKey: ['fridge', 'expiring'], queryFn: client.expiring, enabled: !!session });
  const shopping = useQuery({ queryKey: ['shopping'], queryFn: () => client.get<unknown[]>('/shopping-list'), enabled: !!session });
  const recommendations = useQuery({ queryKey: ['recommendations', session?.id, guest],
    queryFn: () => session ? client.recommendations() : client.preview(guest), enabled: !!session || (!account.isPending && guest.length > 0) });
  const matches = new Map(recommendations.data?.map(item => [item.id, item]));
  const recipes = catalog.data?.map(item => matches.get(item.id) ?? item) ?? [];
  const featured = recipes[0];
  const recommended = recommendations.data?.find(item => item.canCook);
  const top = recommended && !featured?.canCook ? recommended : featured;
  const popular = recipes.filter(item => item.id !== top?.id).slice(0, 3);
  const soon = (session ? expiring.data ?? [] : guest.filter(nearExpiry)).slice(0, 3);
  const date = new Intl.DateTimeFormat('ru-RU', { weekday: 'long', month: 'long', day: 'numeric' }).format(new Date());

  return <Shell>
    <section className="welcome-row">
      <div><p className="welcome-date">{date}</p><h1>{session ? `Привет, ${session.displayName.trim().split(/\s+/)[0]}!` : 'Привет!'}</h1>
        <p>Что приготовим сегодня из того, что уже есть дома?</p></div>
      <Link className="button" to="/fridge?add=1"><Plus size={19}/>Добавить продукт</Link>
    </section>
    <div className="home-bento">
      <section className="daily-recipe">
        <img src={top?.imageUrl || '/hero/salad.webp'} alt="" />
        <div className="daily-content">
          <span className="daily-label"><Sparkles size={15}/>{top ? 'Рекомендация дня' : 'Рекомендации'}</span>
          <h2>{top?.title ?? 'Что приготовить?'}</h2>
          <p>{top ? top.shortDescription || top.description : 'Добавьте продукты, чтобы увидеть подходящие блюда.'}</p>
          <div className="daily-actions">
            <Link className="button daily-button" to={top ? `/recipes/${top.id}` : '/recommendations'}>{top ? 'Смотреть рецепт' : 'Что приготовить?'}</Link>
            {top && typeof top.matchPercentage === 'number' && <span className={`match-pill ${top.canCook ? 'ready' : 'partial'}`}>
              {top.canCook ? <Check size={16}/> : <Sparkles size={16}/>} {top.matchPercentage}% совпадение
            </span>}
          </div>
        </div>
      </section>
      <section className="expiry-card">
        <div className="expiry-heading"><div><p>Не дайте пропасть</p><h2>Скоро истекает срок</h2></div><span className="expiry-icon"><Clock3 size={19}/></span></div>
        {soon.length ? <ul>{soon.map((item, index) => <li key={item.id}>
          <span className={`product-tile product-tile-${index}`}><Leaf size={17}/></span><span className="expiry-product"><strong>{item.name}</strong><small>{item.quantity} {unitName[item.unit]}</small></span>
          {item.expirationDate && <time dateTime={item.expirationDate}>{new Intl.DateTimeFormat('ru-RU', { day: 'numeric', month: 'long' }).format(new Date(`${item.expirationDate}T12:00:00`))}</time>}
        </li>)}</ul> : <p className="expiry-empty">{expiring.isFetching ? 'Проверяем сроки…' : 'Нет партий с истекающим сроком.'}</p>}
        <Link className="text-link" to="/fridge?filter=expiring">Посмотреть продукты</Link>
      </section>
    </div>
    <div className="home-stats">
      <Link to="/fridge"><span className="product-tile"><Refrigerator size={21}/></span><span><strong>{session ? fridge.data?.length ?? '…' : guest.length}</strong><small>Продуктов в холодильнике</small></span></Link>
      <Link to="/recommendations?group=ready"><span className="product-tile"><CookingPot size={21}/></span><span><strong>{recommendations.isFetching ? '…' : recommendations.data?.filter(item => item.canCook).length ?? 0}</strong><small>Можно приготовить</small></span></Link>
      <Link to="/shopping-list"><span className="product-tile"><ShoppingCart size={21}/></span><span><strong>{session ? shopping.data?.length ?? '…' : '—'}</strong><small>В списке покупок</small></span></Link>
    </div>
    <section className="home-recipes">
      <div className="section-title"><div><h2>Популярные рецепты</h2><p>Идеи для вкусного обеда или ужина</p></div><Link className="text-link" to="/recipes">Все рецепты</Link></div>
      {catalog.isPending ? <div className="loading" role="status">Загружаем рецепты…</div>
        : catalog.error ? <div className="error" role="alert">{messageOf(catalog.error)} <button className="text-button" onClick={() => catalog.refetch()}>Повторить</button></div>
        : popular.length ? <div className="recipe-grid">{popular.map(item => <RecipeCard key={item.id} recipe={item}/>)}</div>
        : <div className="empty">В каталоге пока нет опубликованных рецептов.</div>}
    </section>
  </Shell>;
}
