import { create } from 'zustand'
interface Transfer { id: string; name: string; percent: number; state: string; error?: string }
interface Ui { view: 'grid' | 'list'; theme: string; transfers: Transfer[]; setView(view: 'grid' | 'list'): void; setTheme(theme: string): void; transfer(t: Transfer): void }
export const useUi = create<Ui>((set) => ({
  view: 'list', theme: localStorage.getItem('theme') ?? 'System', transfers: [],
  setView: view => set({ view }),
  setTheme: theme => { localStorage.setItem('theme', theme); set({ theme }) },
  transfer: transfer => set(s => ({ transfers: [...s.transfers.filter(x => x.id !== transfer.id), transfer] })),
}))
