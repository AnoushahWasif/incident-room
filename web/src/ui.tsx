import type { Role } from './api';

const button = 'min-h-11 rounded px-4 disabled:opacity-60';
export const buttonClass = {
  main: `${button} bg-blue-800 font-medium text-white hover:bg-blue-900`,
  quiet: `${button} border border-slate-500 bg-white hover:bg-slate-100`,
};
export const inputClass = 'mt-1 block w-full rounded border border-slate-500 bg-white px-3 py-2 text-base';

export const severities = ['Critical', 'High', 'Medium', 'Low'] as const;
export const roles: Record<Role, string> = { viewer: 'Viewer', responder: 'Responder', lead: 'Lead' };

const severityClass = ['bg-red-800 text-white', 'bg-orange-200 text-orange-950', 'bg-yellow-100 text-yellow-950', 'bg-slate-200 text-slate-900'];

export function Severity({ level }: { level: number }) {
  return <span className={`rounded px-2 py-0.5 text-sm font-medium ${severityClass[level - 1] ?? ''}`}>{severities[level - 1] ?? 'Unknown'}</span>;
}

export function Problem({ text }: { text: string | null }) {
  return text === null ? null : (
    <p role="alert" className="rounded border border-red-300 bg-red-50 p-3 text-red-900">
      {text}
    </p>
  );
}

const timeFormat = new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeStyle: 'medium' });

export function Time({ at }: { at: string }) {
  return <time dateTime={at}>{timeFormat.format(new Date(at))}</time>;
}
