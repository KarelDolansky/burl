import { api } from './client';
import { ensureOk, unwrap } from './problem';
import type { components } from './schema';

export type BrokenObject = components['schemas']['BrokenObject'];
export type HeadChoices = components['schemas']['HeadChoices'];
export type IndexCondition = components['schemas']['IndexCondition'];
export type RepairPlan = components['schemas']['RepairPlan'];
export type RepairResult = components['schemas']['RepairResult'];
export type RepositoryCheck = components['schemas']['RepositoryCheck'];

/** What a repaired HEAD names: a branch, or a commit without one. */
export interface HeadTarget {
  branch: string | null;
  commit: string | null;
}

/** What is damaged and what can bring it back. 409 `head-damaged` when HEAD has to be repaired first. */
export async function inspectDamage(repoId: string, signal: AbortSignal): Promise<RepairPlan> {
  return unwrap(
    'GET /api/repos/{repoId}/repair',
    await api.GET('/api/repos/{repoId}/repair', { params: { path: { repoId } }, signal }),
  );
}

/** Repairs what `plan` lists; 409 `repair-outdated` when something else is damaged now, and nothing is done. */
export async function repairRepository(repoId: string, plan: RepairPlan): Promise<RepairResult> {
  return unwrap(
    'POST /api/repos/{repoId}/repair',
    await api.POST('/api/repos/{repoId}/repair', {
      params: { path: { repoId } },
      body: { index: plan.index === 'Repairable', objects: plan.objects.map((object) => object.id) },
    }),
  );
}

/** Brings the HEAD or index from before a repair back; 409 `repair-undo-conflict` when it has changed since. */
export async function undoRepair(repoId: string, id: string): Promise<void> {
  ensureOk(
    'POST /api/repos/{repoId}/repair/undo',
    await api.POST('/api/repos/{repoId}/repair/undo', { params: { path: { repoId } }, body: { id } }),
  );
}

/** Has git follow all branches, tags, stashes and reflogs; that takes minutes in a large repository. */
export async function checkRepository(repoId: string, signal: AbortSignal): Promise<RepositoryCheck> {
  return unwrap(
    'POST /api/repos/{repoId}/repair/check',
    await api.POST('/api/repos/{repoId}/repair/check', { params: { path: { repoId } }, signal }),
  );
}

/** Writes the damaged HEAD of the repository in `path`, which git cannot open; returns the id of the repair. */
export async function repairHead(path: string, { branch, commit }: HeadTarget): Promise<string> {
  const { id } = unwrap(
    'POST /api/repos/repair-head',
    await api.POST('/api/repos/repair-head', { body: { path, branch, commit } }),
  );
  return id;
}
