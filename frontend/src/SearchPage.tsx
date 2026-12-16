import { Link, useSearchParams } from 'react-router-dom';
import { useQuery } from '@tanstack/react-query';
import { BookOpen, Refrigerator, Search } from 'lucide-react';
import { client, messageOf } from './api';
import { RecipeCard, unitName } from './Workspace';

const recipeLimit = 6;

export default function SearchPage() {
  const [params] = useSearchParams();
  const query = (params.get('q') ?? '').trim();
  const canSearch = query.length >= 2;
  const ingredients = useQuery({
    queryKey: ['ingredient-search', query],
    queryFn: ({ signal }) => client.ingredients(query, signal),
    enabled: canSearch,
  });
  const recipes = useQuery({
    queryKey: ['search-recipes', query],
    queryFn: () => client.recipes({ search: query, page: 1, pageSize: recipeLimit }),
    enabled: canSearch,
  });

  if (!canSearch) return <section className="search-page">
    <div className="page-head"><div><h1>Поиск</h1><p>Введите минимум два символа в строке поиска.</p></div></div>
    <div className="empty"><Search size={34}/><h2>Что найдём?</h2><p>Ищите продукты и рецепты по названию.</p></div>
  </section>;

  const productItems = ingredients.data ?? [];
  const recipeItems = recipes.data?.items ?? [];
  const loading = ingredients.isPending || recipes.isPending;

  return <section className="search-page">
    <div className="page-head"><div><h1>Результаты поиска</h1><p>По запросу «{query}»</p></div></div>
    {loading && <div className="loading" role="status">Ищем продукты и рецепты…</div>}
    <div className="search-results">
      <section className="search-section" aria-labelledby="product-results-title">
        <div className="search-section-title"><div><Refrigerator size={21}/><h2 id="product-results-title">Продукты</h2></div>
          {!ingredients.isPending && <span>{productItems.length}</span>}</div>
        {ingredients.error ? <div className="error" role="alert">{messageOf(ingredients.error)} <button className="text-button" onClick={() => ingredients.refetch()}>Повторить</button></div>
          : !ingredients.isPending && (productItems.length ? <div className="search-product-list">{productItems.map(item => <Link key={item.id}
            to={`/fridge?${new URLSearchParams({ add: '1', ingredientId: item.id })}`} className="search-product">
            <span><strong>{item.name}</strong><small>{item.category} · базовая единица: {unitName[item.baseUnit]}</small></span><span className="search-product-add">В холодильник</span>
          </Link>)}</div> : <div className="empty search-empty"><p>Продукты не найдены.</p></div>)}
      </section>
      <section className="search-section" aria-labelledby="recipe-results-title">
        <div className="search-section-title"><div><BookOpen size={21}/><h2 id="recipe-results-title">Рецепты</h2></div>
          {!recipes.isPending && <span>{recipes.data?.total ?? 0}</span>}</div>
        {recipes.error ? <div className="error" role="alert">{messageOf(recipes.error)} <button className="text-button" onClick={() => recipes.refetch()}>Повторить</button></div>
          : !recipes.isPending && (recipeItems.length ? <><div className="recipe-grid">{recipeItems.map(item => <RecipeCard key={item.id} recipe={item} matching={false}/>)}</div>
            {(recipes.data?.total ?? 0) > recipeItems.length && <Link className="text-link search-all-recipes" to={`/recipes?${new URLSearchParams({ q: query })}`}>Все рецепты по запросу</Link>}</>
            : <div className="empty search-empty"><p>Рецепты не найдены.</p></div>)}
      </section>
    </div>
    {!loading && !ingredients.error && !recipes.error && !productItems.length && !recipeItems.length && <p className="search-no-results">Попробуйте другое название или более короткий запрос.</p>}
  </section>;
}
