import { useEffect, useMemo, useState } from 'react';
import { Navigate } from 'react-router-dom';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useForm } from 'react-hook-form';
import { z } from 'zod';
import { zodResolver } from '@hookform/resolvers/zod';
import { CheckCircle2, KeyRound, Leaf, Save, UserRound } from 'lucide-react';
import { client, Ingredient, messageOf, Preferences } from './api';

type Category = { id: string; name: string; slug: string };
type Allergen = { id: string; name: string };
type ProfileForm = { displayName: string };
type PasswordForm = { currentPassword: string; newPassword: string; confirmPassword: string };

const profileSchema = z.object({ displayName: z.string().trim().min(2, 'Введите имя из двух или более символов.').max(100) });
const passwordSchema = z.object({
  currentPassword: z.string().min(1, 'Введите текущий пароль.'),
  newPassword: z.string().min(8, 'Новый пароль должен содержать не менее 8 символов.'),
  confirmPassword: z.string(),
}).refine(value => value.newPassword === value.confirmPassword, { message: 'Пароли не совпадают.', path: ['confirmPassword'] });

const emptyPreferences = (): Preferences => ({
  preferredCookingTimeMinutes: null,
  strictTimeLimit: false,
  vegetarian: false,
  vegan: false,
  timeZone: Intl.DateTimeFormat().resolvedOptions().timeZone || 'Europe/Moscow',
  preferredCategoryIds: [],
  excludedIngredientIds: [],
  allergens: [],
});

function ToggleList({
  name, values, active, onChange,
}: { name: string; values: { id: string; name: string }[]; active: string[]; onChange: (items: string[]) => void }) {
  const flip = (id: string) => onChange(active.includes(id) ? active.filter(value => value !== id) : [...active, id]);
  return <fieldset><legend>{name}</legend><div className="checks">{values.length ? values.map(value => <label key={value.id}><input type="checkbox" checked={active.includes(value.id)} onChange={() => flip(value.id)}/>{value.name}</label>) : <p>Список пока пуст.</p>}</div></fieldset>;
}

export default function ProfilePage() {
  const cache = useQueryClient();
  const account = useQuery({ queryKey: ['me'], queryFn: client.me, retry: false });
  const preferences = useQuery({ queryKey: ['preferences'], queryFn: client.preferences, enabled: !!account.data });
  const categories = useQuery({ queryKey: ['recipe-categories'], queryFn: client.categories, enabled: !!account.data });
  const ingredients = useQuery({ queryKey: ['ingredients', 'profile'], queryFn: client.allIngredients, enabled: !!account.data });
  const allergens = useQuery({ queryKey: ['allergens'], queryFn: () => client.get<Allergen[]>('/allergens'), enabled: !!account.data });
  const [values, setValues] = useState<Preferences>(emptyPreferences);
  const [allergenIds, setAllergenIds] = useState<string[]>([]);
  const [savedNotice, setSavedNotice] = useState('');

  const profile = useForm<ProfileForm>({ resolver: zodResolver(profileSchema), defaultValues: { displayName: '' } });
  const password = useForm<PasswordForm>({ resolver: zodResolver(passwordSchema), defaultValues: { currentPassword: '', newPassword: '', confirmPassword: '' } });

  useEffect(() => { if (account.data) profile.reset({ displayName: account.data.displayName }); }, [account.data, profile]);
  useEffect(() => {
    if (!preferences.data) return;
    setValues(preferences.data);
    const mapped = allergens.data?.filter(item => preferences.data.allergens.some(name => name.localeCompare(item.name, 'ru', { sensitivity: 'accent' }) === 0)).map(item => item.id) ?? [];
    setAllergenIds(mapped);
  }, [preferences.data, allergens.data]);

  const updateName = useMutation({
    mutationFn: (data: ProfileForm) => client.put<void>('/auth/profile', data),
    onSuccess: async () => { await cache.invalidateQueries({ queryKey: ['me'] }); setSavedNotice('Имя сохранено.'); },
  });
  const updatePassword = useMutation({
    mutationFn: (data: PasswordForm) => client.put<void>('/auth/password', data),
    onSuccess: () => { password.reset(); setSavedNotice('Пароль изменён.'); },
  });
  const updatePreferences = useMutation({
    mutationFn: () => client.savePreferences({ ...values, allergenIds }),
    onSuccess: async () => {
      await Promise.all([cache.invalidateQueries({ queryKey: ['preferences'] }), cache.invalidateQueries({ queryKey: ['recommendations'] })]);
      setSavedNotice('Настройки рекомендаций сохранены.');
    },
  });

  const visibleIngredients = useMemo(() => ingredients.data?.slice(0, 40) ?? [], [ingredients.data]);
  if (account.isLoading) return <div className="loading">Загружаем личный кабинет…</div>;
  if (!account.data) return <Navigate to="/login" replace/>;

  return <>
    <section className="page-head"><div><p className="eyebrow"><UserRound/> Личный кабинет</p><h1>Ваши настройки</h1><p>{account.data.email}</p></div></section>
    {savedNotice && <p className="notice" role="status"><CheckCircle2 size={17}/>{savedNotice}</p>}
    <div className="settings">
      <form className="settings-card" onSubmit={profile.handleSubmit(data => updateName.mutate(data))} noValidate>
        <h2>Личные данные</h2><label>Ваше имя<input {...profile.register('displayName')} autoComplete="name"/></label>
        {profile.formState.errors.displayName && <p className="error" role="alert">{profile.formState.errors.displayName.message}</p>}
        {updateName.error && <p className="error" role="alert">{messageOf(updateName.error)}</p>}
        <button className="button" disabled={updateName.isPending}><Save size={17}/>Сохранить имя</button>
      </form>

      <form className="settings-card" onSubmit={password.handleSubmit(data => updatePassword.mutate(data))} noValidate>
        <h2>Смена пароля</h2><label>Текущий пароль<input {...password.register('currentPassword')} type="password" autoComplete="current-password"/></label>
        <label>Новый пароль<input {...password.register('newPassword')} type="password" autoComplete="new-password"/></label>
        <label>Повторите пароль<input {...password.register('confirmPassword')} type="password" autoComplete="new-password"/></label>
        {Object.values(password.formState.errors).map(error => <p className="error" role="alert" key={error.message}>{error.message}</p>)}
        {updatePassword.error && <p className="error" role="alert">{messageOf(updatePassword.error)}</p>}
        <button className="button" disabled={updatePassword.isPending}><KeyRound size={17}/>Изменить пароль</button>
      </form>

      <form className="settings-card" onSubmit={event => { event.preventDefault(); updatePreferences.mutate(); }}>
        <h2>Пищевые предпочтения</h2><p>Ограничения применяются к рекомендациям до их сортировки.</p>
        <label><input type="checkbox" checked={values.vegetarian} onChange={event => setValues(current => ({ ...current, vegetarian: event.target.checked, vegan: event.target.checked ? current.vegan : false }))}/>Вегетарианское питание</label>
        <label><input type="checkbox" checked={values.vegan} onChange={event => setValues(current => ({ ...current, vegan: event.target.checked, vegetarian: event.target.checked || current.vegetarian }))}/>Веганское питание</label>
        <div className="two"><label>Предпочтительное время, мин.<input type="number" min="1" max="1440" value={values.preferredCookingTimeMinutes ?? ''} onChange={event => setValues(current => ({ ...current, preferredCookingTimeMinutes: event.target.value ? Number(event.target.value) : null }))}/></label><label>Часовой пояс<input value={values.timeZone} onChange={event => setValues(current => ({ ...current, timeZone: event.target.value }))}/></label></div>
        <label><input type="checkbox" checked={values.strictTimeLimit} disabled={!values.preferredCookingTimeMinutes} onChange={event => setValues(current => ({ ...current, strictTimeLimit: event.target.checked }))}/>Исключать рецепты дольше указанного времени</label>
        <ToggleList name="Любимые категории" values={categories.data ?? []} active={values.preferredCategoryIds} onChange={items => setValues(current => ({ ...current, preferredCategoryIds: items }))}/>
        <ToggleList name="Исключить ингредиенты" values={visibleIngredients as Ingredient[]} active={values.excludedIngredientIds} onChange={items => setValues(current => ({ ...current, excludedIngredientIds: items }))}/>
        <ToggleList name="Аллергены" values={allergens.data ?? []} active={allergenIds} onChange={setAllergenIds}/>
        {(preferences.error || categories.error || ingredients.error || allergens.error || updatePreferences.error) && <p className="error" role="alert">{messageOf(preferences.error || categories.error || ingredients.error || allergens.error || updatePreferences.error)}</p>}
        <button className="button" disabled={updatePreferences.isPending}><Leaf size={17}/>Сохранить настройки</button>
      </form>
    </div>
  </>;
}
