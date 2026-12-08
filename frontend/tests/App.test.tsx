import { render, screen } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { vi, describe, expect, it } from 'vitest';
vi.mock('../src/api',()=>({
  client:{
    me:vi.fn().mockResolvedValue(null), recommendations:vi.fn().mockResolvedValue([]), preview:vi.fn().mockResolvedValue([]),
    fridge:vi.fn().mockResolvedValue([]), recipes:vi.fn().mockResolvedValue({items:[],total:0}),
    categories:vi.fn().mockResolvedValue([]), get:vi.fn().mockResolvedValue([]), expiring:vi.fn().mockResolvedValue([]), favorites:vi.fn().mockResolvedValue([]),
  },
  messageOf:vi.fn().mockReturnValue('Ошибка'),
}));
import { App } from '../src/App';
function view(path='/'){return render(<QueryClientProvider client={new QueryClient({defaultOptions:{queries:{retry:false}}})}><MemoryRouter initialEntries={[path]}><App/></MemoryRouter></QueryClientProvider>)}
describe('FridgeChef UI',()=>{it('shows the workspace greeting',()=>{view();expect(screen.getByRole('heading',{name:'Привет!',level:1})).toBeInTheDocument()});it('shows empty fridge state',async()=>{view('/fridge');expect(await screen.findByText(/холодильник пока пуст/i)).toBeInTheDocument()})});
