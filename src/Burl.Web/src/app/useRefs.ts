import { useQuery } from '@tanstack/react-query';
import { fetchRefs, type RefList } from '../api/history';
import { queryKeys } from '../api/queryKeys';

const readable = (list: RefList) => list.refs;
const unreadable = (list: RefList) => list.unreadable;

function useRefList<T>(repoId: string, select: (list: RefList) => T) {
  return useQuery({
    queryKey: queryKeys.refs(repoId),
    queryFn: ({ signal }) => fetchRefs(repoId, signal),
    select,
  });
}

/** Branches, remote-tracking branches and tags of a repository, from one read that all its views share. */
export function useRefs(repoId: string) {
  return useRefList(repoId, readable);
}

/** The refs git cannot follow to an object, which are missing from {@link useRefs}. */
export function useUnreadableRefs(repoId: string) {
  return useRefList(repoId, unreadable);
}
