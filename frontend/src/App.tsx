import { lazy, type ReactNode, Suspense, useState } from 'react';
import { Link, Navigate, Route, Routes, useNavigate } from 'react-router-dom';
import { useMutation, useQueryClient } from '@tanstack/react-query';
import { Leaf, LockKeyhole } from 'lucide-react';
import { z } from 'zod';
import { client, messageOf } from './api';
import { Home, Shell, useSession } from './Workspace';
import Fridge from './Fridge';
import { Recipes, Recommendations } from './Discovery';
import './features.css';
import './admin.css';

const RecipePage = lazy(() => import('./FeaturePages').then(module => ({ default: module.RecipePage })));
const ShoppingPage = lazy(() => import('./FeaturePages').then(module => ({ default: module.ShoppingPage })));
const FavoritesPage = lazy(() => import('./FeaturePages').then(module => ({ default: module.FavoritesPage })));
const HistoryPage = lazy(() => import('./FeaturePages').then(module => ({ default: module.HistoryPage })));
const AdminPage = lazy(() => import('./AdminPage'));
const ProfilePage = lazy(() => import('./ProfilePage'));
const SearchPage = lazy(() => import('./SearchPage'));

const emailSchema = z.email('Проверьте адрес электронной почты.');
const registerSchema = z.object({
  displayName: z.string().trim().min(1, 'Введите имя.').max(100, 'Имя слишком длинное.'),
  email: emailSchema,
  password: z.string().min(8, 'Пароль должен содержать не менее 8 символов.'),
  confirmPassword: z.string(),
}).refine(value => value.password === value.confirmPassword, { message: 'Пароли не совпадают.' });

function Auth() {
  const navigate = useNavigate();
  const cache = useQueryClient();
  const [mode, setMode] = useState<'login' | 'register'>('login');
  const [form, setForm] = useState({ displayName: '', email: '', password: '', confirmPassword: '' });
  const register = mode === 'register';
  const mutation = useMutation({ mutationFn: async () => {
    const email = emailSchema.safeParse(form.email.trim());
    if (!email.success) throw new Error(email.error.issues[0].message);
    if (register) {
      const validation = registerSchema.safeParse({ ...form, email: email.data });
      if (!validation.success) throw new Error(validation.error.issues[0].message);
      await client.register(validation.data);
    }
    await client.login({ email: email.data, password: form.password });
  }, onSuccess: async () => {
    cache.clear();
    await cache.fetchQuery({ queryKey: ['me'], queryFn: client.me });
    navigate('/fridge');
  } });

  return <div className="auth-wrap"><form className="auth-card" onSubmit={event => { event.preventDefault(); mutation.mutate(); }}>
    <div className="brand-icon"><Leaf/></div><h1>{register ? 'Создайте аккаунт' : 'С возвращением'}</h1>
    <p>Ваши продукты, рецепты и покупки в одном месте.</p>
    {register && <label>Имя<input required maxLength={100} autoComplete="name" value={form.displayName}
      onChange={event => setForm({ ...form, displayName: event.target.value })}/></label>}
    <label>Email<input type="email" required autoComplete="email" value={form.email}
      onChange={event => setForm({ ...form, email: event.target.value })}/></label>
    <label>Пароль<input type="password" required minLength={register ? 8 : undefined} value={form.password}
      autoComplete={register ? 'new-password' : 'current-password'} onChange={event => setForm({ ...form, password: event.target.value })}/></label>
    {register && <label>Подтверждение пароля<input type="password" required value={form.confirmPassword} autoComplete="new-password"
      onChange={event => setForm({ ...form, confirmPassword: event.target.value })}/></label>}
    {mutation.error && <div className="error" role="alert">{messageOf(mutation.error)}</div>}
    <button className="button full" disabled={mutation.isPending}>{mutation.isPending ? 'Проверяем…' : register ? 'Зарегистрироваться' : 'Войти'}</button>
    <button className="text-button" type="button" onClick={() => { mutation.reset(); setMode(register ? 'login' : 'register'); }}>
      {register ? 'Уже есть аккаунт? Войти' : 'Нет аккаунта? Зарегистрироваться'}
    </button>
  </form></div>;
}

function Private({ children, admin = false }: { children: ReactNode; admin?: boolean }) {
  const account = useSession();
  if (account.isPending) return <div className="loading" role="status">Проверяем вход…</div>;
  if (account.error) return <div className="error" role="alert">{messageOf(account.error)} <button className="text-button" onClick={() => account.refetch()}>Повторить</button></div>;
  if (!account.data) return <div className="empty"><LockKeyhole size={32}/><h1>Войдите в аккаунт</h1>
    <p>В аккаунте доступны покупки, избранное и история готовки.</p><Link className="button" to="/login">Войти</Link></div>;
  if (admin && !account.data.roles.some(role => role === 'Admin' || role === 'CatalogEditor')) return <div className="empty"><LockKeyhole size={32}/><h1>Доступ ограничен</h1><p>Этот раздел доступен администраторам и редакторам каталога.</p></div>;
  return <>{children}</>;
}

function WorkspacePage({ children }: { children: ReactNode }) {
  return <Shell><Suspense fallback={<div className="loading" role="status">Загружаем страницу…</div>}>{children}</Suspense></Shell>;
}

export function App() {
  return <Routes>
    <Route path="/" element={<Home/>}/>
    <Route path="/fridge" element={<WorkspacePage><Fridge/></WorkspacePage>}/>
    <Route path="/recommendations" element={<WorkspacePage><Recommendations/></WorkspacePage>}/>
    <Route path="/search" element={<WorkspacePage><SearchPage/></WorkspacePage>}/>
    <Route path="/recipes" element={<WorkspacePage><Recipes/></WorkspacePage>}/>
    <Route path="/recipes/:id" element={<WorkspacePage><RecipePage/></WorkspacePage>}/>
    <Route path="/shopping-list" element={<WorkspacePage><Private><ShoppingPage/></Private></WorkspacePage>}/>
    <Route path="/favorites" element={<WorkspacePage><Private><FavoritesPage/></Private></WorkspacePage>}/>
    <Route path="/history" element={<WorkspacePage><Private><HistoryPage/></Private></WorkspacePage>}/>
    <Route path="/profile" element={<WorkspacePage><Private><ProfilePage/></Private></WorkspacePage>}/>
    <Route path="/admin" element={<WorkspacePage><Private admin><AdminPage/></Private></WorkspacePage>}/>
    <Route path="/login" element={<WorkspacePage><Auth/></WorkspacePage>}/>
    <Route path="*" element={<Navigate to="/" replace/>}/>
  </Routes>;
}
