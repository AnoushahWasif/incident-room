import type { Role } from './api';

/** Severity 1 is the first. */
export const severities = ['Critical', 'High', 'Medium', 'Low'] as const;
export const roles: Record<Role, string> = { viewer: 'Viewer', responder: 'Responder', lead: 'Lead' };
