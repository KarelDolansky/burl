import { useQuery } from '@tanstack/react-query';
import { fetchAppInfo } from '../api/appInfo';
import { queryKeys } from '../api/queryKeys';

/** The running version, for example `Burl 1.2.3`; the tooltip adds the commit it was built from. */
export function AppVersion() {
  const info = useQuery({ queryKey: queryKeys.appInfo, queryFn: fetchAppInfo });
  if (info.data === undefined) {
    return null;
  }
  const [version, commit] = info.data.version.split('+', 2);
  return (
    <span
      className="text-small text-muted select-text"
      title={commit === undefined ? undefined : `Commit ${commit}`}
    >
      Burl {version}
    </span>
  );
}
