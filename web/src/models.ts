export const rules = {
  Layers: ['Ізоляція шарів', 'Контролери не звертаються безпосередньо до контексту БД чи сутностей домену.'],
  Sync: ['Синхронні виклики', 'Перевіряти прямі HTTP- та gRPC-виклики між вибраними сервісами.'],
  Cycle: ['Циклічні залежності', 'Шукати замкнені ланцюжки викликів і посилань між проєктами.'],
  Database: ['Ізоляція даних', 'Виявляти чужі контексти БД, сутності та прямі SQL-запити.'],
  Readiness: ['Готовність до ШІ', 'Виявляти слабкі типи DTO й відсутність описів операцій API.'],
  Contract: ['Сумісність контрактів', 'Зіставляти поля, типи й маршрути з базовим знімком.'],
  Boundary: ['Межі доменів', 'Модель перевіряє, чи не розкриває сервіс внутрішні дані іншого домену.']
} as const;
export type Rule = keyof typeof rules;
export const levels = { Critical: 'Критичні', Warning: 'Попередження', Info: 'Інформаційні' };
export type Severity = keyof typeof levels;
export type Mode = 'Static' | 'Hybrid' | 'Ai';
export const modes = { Static: 'Статичний', Hybrid: 'Гібридний', Ai: 'Лише ШІ' };
export const states = { Queued: 'У черзі', Running: 'У процесі', Completed: 'Завершено', Failed: 'Помилка' };
export interface Policy { rules: Partial<Record<Rule, Severity>>; syncPairs: {from:string; to:string}[] }
export interface Project { id: string; name: string; policy: Policy }
export interface Account { name: string; role: 'Admin' | 'Architect' | 'Developer' }
export interface Workspace extends Account { model: string; provider: string; policy: Policy }
export interface Fact {
  service: string; kind: string; name: string; target: string | null; value: string | null; documented: boolean;
  at: { file: string; line: number; snippet: string };
}
export interface Metric { name:string; files:number; incoming:number; outgoing:number; instability:number|null }
export interface Finding {
  rule: Rule; severity: Severity; evidence: Fact; message: string; tip: string; previous: boolean; aiTip: string | null;
}
export interface Report {
  model: { facts: Fact[]; warnings: string[]; partial: boolean };
  metrics: Metric[]; policy: Policy; components: string[][]; mode: Mode; findings: Finding[];
  scores: { health:number|null; readiness:number|null; debt:number; checked:number; weak:number };
  ai: {provider:string; model:string; inputTokens:number; outputTokens:number; rejected:number; omitted:number; cached:boolean; error:string|null} | null;
}
export interface Scan {
  id:string; projectId:string; fileName:string; mode:Mode; state:keyof typeof states; progress:number; created:string;
  finished?:string; error?:string; health:number|null; readiness:number|null; debt:number|null; issues:number|null;
  baselineId?:string; roots:string[]; sha256?:string;
}
export interface Delta {added:Finding[]; removed:Finding[]; unchanged:number}
export interface Revision {version:number; report:Report; delta:Delta|null}

export async function api<T>(path:string, body?:object, method=body ? 'POST' : 'GET'): Promise<T> {
  const token = sessionStorage.getItem('access');
  const headers = new Headers();
  if (token) headers.set('Authorization','Bearer ' + token);
  if (body && !(body instanceof FormData)) headers.set('Content-Type','application/json');
  const response = await fetch('/api/' + path, { method, headers, body: body instanceof FormData ? body : JSON.stringify(body) });
  if (!response.ok) {
    if (response.status === 401 && path !== 'login') {
      sessionStorage.removeItem('access');
      window.dispatchEvent(new Event('sessionexpired'));
    }
    const error = await response.json().catch(() => null);
    const messages:Record<number,string> = {
      400:'Перевірте введені дані.', 401:path === 'login' ? 'Неправильне ім’я або пароль.' : 'Сеанс завершено. Увійдіть знову.',
      403:'Недостатньо прав для цієї дії.', 404:'Запис не знайдено.', 413:'Файл перевищує ліміт 20 МіБ.',
      429:'Забагато запитів. Спробуйте пізніше.'
    };
    throw new Error(error?.detail || messages[response.status] || 'Сервер не зміг виконати запит.');
  }
  return response.json();
}

export function download(name:string, value:unknown) {
  const link = document.createElement('a');
  link.href = URL.createObjectURL(new Blob([JSON.stringify(value, null, 2)], {type:'application/json'}));
  link.download = name + '.json';
  link.click();
  setTimeout(() => URL.revokeObjectURL(link.href), 5000);
}
