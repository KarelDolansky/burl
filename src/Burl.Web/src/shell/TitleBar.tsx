import { noop, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Fragment, useLayoutEffect, useRef, useState, type KeyboardEvent, type MouseEvent } from 'react';
import { Link, NavLink, useMatch, useNavigate } from 'react-router';
import { queryKeys } from '../api/queryKeys';
import {
  closeRepository,
  listRepositories,
  orderRepositories,
  type RepositoryInfo,
} from '../api/repositories';
import type { ThemePreference } from '../api/settings';
import { nextTheme } from '../app/theme';
import { useRepositoryStates } from '../app/useRepositoryState';
import { commitDraftOf } from '../changes/commitDraftKeeper';
import { usePreferences } from '../app/usePreferences';
import { repositoryTitle } from '../app/paths';
import { UnsavedChangesDialog } from '../edit/UnsavedChangesDialog';
import { gitSettingsPath } from '../gitSettings/gitSettingsPath';
import { CommandHandler } from '../keyboard/CommandHandler';
import { useCommand, useKeymap } from '../keyboard/useCommand';
import { useDirtyPaths, useEditBuffers } from '../edit/useEditBuffers';
import { TabGroupEditor } from '../tabs/TabGroupEditor';
import {
  groupColor,
  groupColorNames,
  groupTint,
  stripRepositories,
  tabStrip,
  type StripItem,
  type TabGroup,
} from '../tabs/tabGroups';
import { groupOf, join, step as stepOf, type Movable } from '../tabs/tabOrder';
import { useTabDrag, type TabDrag } from '../tabs/useTabDrag';
import { useTabLayout, useTabSession, useTabViews } from '../tabs/useTabSession';
import { ContextMenu, type MenuAction } from '../ui/ContextMenu';
import { DismissibleError } from '../ui/DismissibleError';
import { AppIcon, CloseIcon, MonitorIcon, MoonIcon, PlusIcon, SettingsIcon, SunIcon } from '../ui/icons';
import { startState } from './startRequest';

/** `tab.goTo1` … `tab.goTo8` go to that tab, `tab.goToLast` to the last one. */
const tabNumberCommands = [1, 2, 3, 4, 5, 6, 7, 8].map((n) => ({ id: `tab.goTo${String(n)}`, index: n - 1 }));

const themeLabels: Record<ThemePreference, string> = {
  System: 'Theme: follow the system',
  Light: 'Theme: light',
  Dark: 'Theme: dark',
};

function ThemeButton() {
  const { preferences, update } = usePreferences();
  const theme = preferences?.theme ?? 'System';
  const label = themeLabels[theme];

  return (
    <button
      type="button"
      className="flex size-7 items-center justify-center rounded-ui text-muted hover:bg-hover hover:text-text"
      title={`${label} (click to change)`}
      aria-label={label}
      disabled={preferences === undefined}
      onClick={() => {
        update({ theme: nextTheme(theme) });
      }}
    >
      {theme === 'System' ? <MonitorIcon /> : theme === 'Light' ? <SunIcon /> : <MoonIcon />}
    </button>
  );
}

type MenuPosition = { x: number; y: number };

/** Opens a context menu from a right click, the context menu key or Shift+F10, below the element for keys. */
function contextMenuHandlers(open: (position: MenuPosition) => void) {
  return {
    onContextMenu: (event: MouseEvent) => {
      event.preventDefault();
      open({ x: event.clientX, y: event.clientY });
    },
    onKeyDown: (event: KeyboardEvent<HTMLElement>) => {
      if (event.key === 'ContextMenu' || (event.key === 'F10' && event.shiftKey)) {
        event.preventDefault();
        const bounds = event.currentTarget.getBoundingClientRect();
        open({ x: bounds.left, y: bounds.bottom });
      }
    },
  };
}

/**
 * Calls `action` for a click with the middle mouse button, instead of what the browser does then: it opens the link in a
 * new window, scrolls with the pointer, or pastes. Older WebKit has no `auxclick` and sends `click` for this button too.
 */
function middleClickHandlers(action: () => void) {
  const onClick = (event: MouseEvent) => {
    if (event.button === 1) {
      event.preventDefault();
      action();
    }
  };
  return {
    onMouseDown: (event: MouseEvent) => {
      if (event.button === 1) {
        event.preventDefault();
      }
    },
    onClick,
    onAuxClick: onClick,
  };
}

function RepositoryTab({
  repository,
  group,
  drag,
  onClose,
  onMenu,
}: {
  repository: RepositoryInfo;
  group: TabGroup | undefined;
  drag: ReturnType<TabDrag['partProps']>;
  onClose: () => void;
  onMenu: (position: MenuPosition) => void;
}) {
  const keymap = useKeymap();
  const directory = repository.location;
  const name = repositoryTitle(repository);
  const isActive = useMatch(`/repo/${repository.id}/*`) !== null;
  const unsaved = useDirtyPaths(repository.id).size > 0;
  const view = useTabViews().get(repository.id) ?? 'changes';
  return (
    <li
      {...drag}
      {...middleClickHandlers(onClose)}
      className={`flex h-[28px] items-center gap-1 rounded-t-ui border-b-2 pr-1 data-dragged:bg-panel data-dragged:shadow-lg data-dragged:ring-1 data-dragged:ring-border ${
        isActive ? 'bg-panel font-semibold text-text' : 'text-muted hover:bg-hover hover:text-text'
      }`}
      style={{
        ...drag.style,
        borderBottomColor: group === undefined ? 'transparent' : groupColor(group.color),
      }}
    >
      <Link
        to={`/repo/${repository.id}/${view}`}
        title={group === undefined ? directory : `${directory} (group ${groupLabel(group)})`}
        aria-current={isActive ? 'page' : undefined}
        draggable={false}
        className="flex h-full max-w-48 items-center truncate rounded-t-ui pl-3"
        {...contextMenuHandlers(onMenu)}
      >
        {unsaved && (
          <span aria-label="Unsaved changes" title="Unsaved changes" className="mr-1 text-accent">
            ●
          </span>
        )}
        {name}
      </Link>
      <button
        type="button"
        aria-label={`Close ${name}`}
        title={keymap.describe('Close', 'tab.close')}
        className="flex size-5 items-center justify-center rounded-ui text-muted hover:bg-hover hover:text-text"
        onClick={onClose}
      >
        <CloseIcon />
      </button>
    </li>
  );
}

function groupLabel(group: TabGroup): string {
  return group.name === '' ? (groupColorNames[group.color] ?? '') : group.name;
}

function GroupLabel({
  group,
  count,
  containsActive,
  drag,
  onMenu,
}: {
  group: TabGroup;
  count: number;
  containsActive: boolean;
  drag: ReturnType<TabDrag['partProps']>;
  onMenu: (position: MenuPosition) => void;
}) {
  const session = useTabSession();
  const tabs = count === 1 ? '1 tab' : `${String(count)} tabs`;
  return (
    <li {...drag} className="flex h-[28px] items-center">
      <button
        type="button"
        aria-expanded={!group.collapsed}
        aria-label={`Group ${groupLabel(group)}, ${tabs}`}
        title={`${groupLabel(group)}: ${tabs} (click to ${group.collapsed ? 'show' : 'hide'} them)`}
        className={`flex h-5 max-w-40 items-center gap-1 rounded-full border px-2 text-small font-semibold text-text ${
          containsActive && group.collapsed ? 'outline-2 outline-offset-1 outline-focus' : ''
        }`}
        style={{ background: groupTint(group.color), borderColor: groupColor(group.color) }}
        onClick={() => {
          session.updateGroup(group.id, { collapsed: !group.collapsed });
        }}
        {...contextMenuHandlers(onMenu)}
      >
        <span className="truncate">{group.name}</span>
        {(group.collapsed || group.name === '') && <span>{String(count)}</span>}
      </button>
    </li>
  );
}

/** Title bar: app icon, the repository tabs in their groups, a tab to open another, the theme switch and the settings. */
export function TitleBar() {
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  const active = useMatch('/repo/:repoId/*')?.params.repoId;
  const repositories = useQuery({ queryKey: queryKeys.repositories, queryFn: listRepositories });
  const buffers = useEditBuffers();
  const states = useRepositoryStates();
  const session = useTabSession();
  const layout = useTabLayout();
  const [closing, setClosing] = useState<{ ids: string[]; action: string } | null>(null);
  const [menu, setMenu] = useState<{ position: MenuPosition; label: string; actions: MenuAction[] } | null>(
    null,
  );
  const [editing, setEditing] = useState<{ groupId: string; position: MenuPosition } | null>(null);
  const strip = tabStrip(repositories.data ?? [], layout);
  const shown = useRef({ active, strip });
  useLayoutEffect(() => {
    shown.current = { active, strip };
  });
  /** Leaves and drops the closed tabs. While they closed, another tab may have been chosen or closed. */
  const removeTabs = async (repoIds: readonly string[]) => {
    const current = shown.current;
    if (current.active !== undefined && repoIds.includes(current.active)) {
      const next = stripRepositories(current.strip)
        .filter((repository) => !repoIds.includes(repository.id))
        .at(-1);
      await navigate(next === undefined ? '/' : `/repo/${next.id}/${session.view(next.id) ?? 'changes'}`);
    }
    for (const repoId of repoIds) {
      const repository = repositories.data?.find((candidate) => candidate.id === repoId);
      if (repository !== undefined) {
        session.rememberClosed({ path: repository.location, view: session.view(repoId) });
      }
      buffers.forget(repoId);
      states.forget(repoId);
      session.forget(repoId);
      queryClient.removeQueries({ queryKey: queryKeys.repository(repoId) });
    }
    await queryClient.invalidateQueries({ queryKey: queryKeys.repositories });
  };
  const close = useMutation({
    mutationFn: async (repoIds: string[]) => {
      const closed: string[] = [];
      try {
        for (const repoId of repoIds) {
          // A browser has few connections: reads that a slow drive keeps waiting would hold this request back.
          await queryClient.cancelQueries({ queryKey: queryKeys.repository(repoId) });
          await commitDraftOf(states.of(repoId), repoId).saveToClose();
          await closeRepository(repoId);
          closed.push(repoId);
        }
      } finally {
        await removeTabs(closed);
        for (const repoId of repoIds.filter((candidate) => !closed.includes(candidate))) {
          void queryClient.invalidateQueries({ queryKey: queryKeys.repository(repoId) });
        }
      }
    },
  });

  const closes = useRef(new Map<string, Promise<unknown>>());
  /** Closes tabs, except those that are closing already. */
  const closeTabs = (repoIds: readonly string[]) => {
    const ids = repoIds.filter((repoId) => !closes.current.has(repoId));
    if (ids.length > 0) {
      const ended = close.mutateAsync(ids).then(noop, noop);
      for (const repoId of ids) {
        closes.current.set(repoId, ended);
        void ended.then(() => closes.current.delete(repoId));
      }
    }
  };

  const { mutate: saveOrder, ...ordering } = useMutation({
    mutationKey: ['order-tabs'],
    // One after the other, so the last order wins.
    scope: { id: 'order-tabs' },
    mutationFn: orderRepositories,
    onSettled: async () => {
      if (queryClient.isMutating({ mutationKey: ['order-tabs'] }) === 1) {
        await queryClient.invalidateQueries({ queryKey: queryKeys.repositories });
      }
    },
  });
  /** Shows the tabs and groups in another order, in one step, and tells the server. */
  const arrange = (next: readonly StripItem[]) => {
    const ordered = stripRepositories(next);
    void queryClient.cancelQueries({ queryKey: queryKeys.repositories });
    // The new groups are shown at once, and the new order with them because it is there already.
    queryClient.setQueryData<RepositoryInfo[]>(queryKeys.repositories, ordered);
    session.regroup(ordered.map(({ id }) => ({ repoId: id, groupId: groupOf(next, id) })));
    saveOrder(ordered.map(({ id }) => id));
  };
  const list = useRef<HTMLUListElement>(null);
  const drag = useTabDrag(list, strip, arrange);
  /** The strip as it is now: a key can come before the last move is shown. */
  const latestStrip = () =>
    tabStrip(queryClient.getQueryData<RepositoryInfo[]>(queryKeys.repositories) ?? [], session.layout());
  const move = (movable: Movable, offset: 1 | -1) => {
    const moved = stepOf(latestStrip(), movable, offset);
    if (moved !== null) {
      arrange(moved.strip);
    }
  };

  const requestClose = (repoIds: string[], action: string) => {
    buffers.afterSaves(() => {
      if (repoIds.some((repoId) => buffers.dirtyPaths(repoId).size > 0)) {
        setClosing({ ids: repoIds, action });
      } else {
        closeTabs(repoIds);
      }
    });
  };

  const nameOf = (repository: RepositoryInfo) => repositoryTitle(repository);

  const keymap = useKeymap();
  const tabs = stripRepositories(strip);
  const showTab = (repository: RepositoryInfo | undefined) => {
    if (repository !== undefined && repository.id !== active) {
      void navigate(`/repo/${repository.id}/${session.view(repository.id) ?? 'changes'}`);
    }
  };
  const step = (offset: 1 | -1) => {
    const index = tabs.findIndex((repository) => repository.id === active);
    const next =
      index < 0 ? (offset === 1 ? 0 : tabs.length - 1) : (index + offset + tabs.length) % tabs.length;
    showTab(tabs[next]);
  };
  const activeRepository = tabs.find((repository) => repository.id === active);
  useCommand('tab.next', () => {
    step(1);
  });
  useCommand('tab.previous', () => {
    step(-1);
  });
  useCommand('tab.goToLast', () => {
    showTab(tabs.at(-1));
  });
  useCommand(
    'tab.close',
    () => {
      if (activeRepository !== undefined) {
        requestClose([activeRepository.id], `Close ${nameOf(activeRepository)}`);
      }
    },
    activeRepository !== undefined,
  );
  const moveActive = (offset: 1 | -1) => {
    if (activeRepository !== undefined) {
      move({ kind: 'tab', id: activeRepository.id }, offset);
    }
  };
  useCommand(
    'tab.moveLeft',
    () => {
      moveActive(-1);
    },
    activeRepository !== undefined,
  );
  useCommand(
    'tab.moveRight',
    () => {
      moveActive(1);
    },
    activeRepository !== undefined,
  );
  useCommand('tab.reopenClosed', () => {
    void Promise.all(closes.current.values()).then(async () => {
      if (session.reopenClosed()) {
        await navigate('/', { state: startState({ kind: 'reopen' }) });
      }
    });
  });

  const tabMenu = (repository: RepositoryInfo, position: MenuPosition) => {
    const current = layout.membership.get(repository.id);
    const actions: MenuAction[] = [
      {
        label: 'Add to new group',
        onSelect: () => {
          const groupId = session.createGroup(repository.id);
          setEditing({ groupId, position });
        },
      },
      ...[...layout.groups.values()]
        .filter((group) => group.id !== current)
        .map((group) => ({
          label: `Add to group “${groupLabel(group)}”`,
          onSelect: () => {
            const joined = join(latestStrip(), repository.id, group.id);
            if (joined !== null) {
              arrange(joined.strip);
            }
          },
        })),
      ...(current === undefined
        ? []
        : [
            {
              label: 'Remove from group',
              onSelect: () => {
                session.removeFromGroup(repository.id);
              },
            },
          ]),
      {
        label: 'Git settings',
        onSelect: () => {
          void navigate(gitSettingsPath(repository.id));
        },
      },
      {
        label: 'Close',
        onSelect: () => {
          requestClose([repository.id], `Close ${nameOf(repository)}`);
        },
      },
    ];
    setMenu({ position, label: `Tab ${nameOf(repository)}`, actions });
  };

  const groupMenu = (group: TabGroup, members: RepositoryInfo[], position: MenuPosition) => {
    setMenu({
      position,
      label: `Group ${groupLabel(group)}`,
      actions: [
        {
          label: 'Edit group…',
          onSelect: () => {
            setEditing({ groupId: group.id, position });
          },
        },
        {
          label: group.collapsed ? 'Show tabs' : 'Hide tabs',
          onSelect: () => {
            session.updateGroup(group.id, { collapsed: !group.collapsed });
          },
        },
        ...([-1, 1] as const)
          .filter((offset) => stepOf(strip, { kind: 'group', id: group.id }, offset) !== null)
          .map((offset) => ({
            label: offset === -1 ? 'Move left' : 'Move right',
            onSelect: () => {
              move({ kind: 'group', id: group.id }, offset);
            },
          })),
        {
          label: 'Ungroup',
          onSelect: () => {
            session.ungroup(group.id);
          },
        },
        {
          label: 'Close group',
          onSelect: () => {
            requestClose(
              members.map((repository) => repository.id),
              `Close group ${groupLabel(group)}`,
            );
          },
        },
      ],
    });
  };

  const renderTab = (repository: RepositoryInfo) => (
    <RepositoryTab
      key={repository.id}
      repository={repository}
      group={layout.groups.get(drag.groupIdOf(repository.id) ?? '')}
      drag={drag.partProps({ kind: 'tab', id: repository.id })}
      onClose={() => {
        requestClose([repository.id], `Close ${nameOf(repository)}`);
      }}
      onMenu={(position) => {
        tabMenu(repository, position);
      }}
    />
  );

  const editedGroup = editing === null ? undefined : layout.groups.get(editing.groupId);

  return (
    <>
      <header className="flex h-[34px] shrink-0 items-end gap-1 border-b border-border bg-titlebar px-2">
        {tabNumberCommands.map((command) => (
          <CommandHandler
            key={command.id}
            id={command.id}
            run={() => {
              showTab(tabs[command.index]);
            }}
          />
        ))}
        <span className="flex h-full items-center pr-2">
          <AppIcon />
        </span>
        <nav aria-label="Repositories" className="flex min-w-0 flex-1 items-end">
          <ul
            ref={list}
            {...drag.listProps}
            className="flex min-w-0 items-end gap-0.5 overflow-x-auto select-none"
          >
            {strip.map((item) =>
              item.kind === 'tab' ? (
                renderTab(item.repository)
              ) : (
                <Fragment key={item.group.id}>
                  <GroupLabel
                    group={item.group}
                    count={item.repositories.length}
                    containsActive={item.repositories.some((repository) => repository.id === active)}
                    drag={drag.partProps({ kind: 'group', id: item.group.id })}
                    onMenu={(position) => {
                      groupMenu(item.group, item.repositories, position);
                    }}
                  />
                  {!item.group.collapsed && item.repositories.map(renderTab)}
                </Fragment>
              ),
            )}
          </ul>
          <NavLink
            to="/"
            end
            aria-label="Open a repository"
            title={keymap.describe('Open a repository', 'repository.open')}
            className={({ isActive }) =>
              `mb-0.5 ml-1 flex size-7 items-center justify-center rounded-ui ${
                isActive ? 'bg-panel text-text' : 'text-muted hover:bg-hover hover:text-text'
              }`
            }
          >
            <PlusIcon />
          </NavLink>
        </nav>
        <div className="flex h-full items-center">
          <ThemeButton />
          <NavLink
            to="/settings"
            aria-label="Settings"
            title={keymap.describe('Settings', 'app.settings')}
            className={({ isActive }) =>
              `flex size-7 items-center justify-center rounded-ui ${
                isActive ? 'bg-panel text-text' : 'text-muted hover:bg-hover hover:text-text'
              }`
            }
          >
            <SettingsIcon />
          </NavLink>
        </div>
        {menu !== null && (
          <ContextMenu
            x={menu.position.x}
            y={menu.position.y}
            label={menu.label}
            actions={menu.actions}
            onClose={() => {
              setMenu(null);
            }}
          />
        )}
        {editing !== null && editedGroup !== undefined && (
          <TabGroupEditor
            group={editedGroup}
            x={editing.position.x}
            y={editing.position.y}
            onClose={() => {
              setEditing(null);
            }}
          />
        )}
        {closing !== null && (
          <UnsavedChangesDialog
            files={closing.ids.flatMap((repoId) =>
              [...buffers.dirtyPaths(repoId)].map((path) => ({
                repoId,
                path,
                label:
                  closing.ids.length === 1
                    ? path
                    : `${repositoryNameById(repositories.data, repoId)}: ${path}`,
              })),
            )}
            action={closing.action}
            onProceed={() => {
              const ids = closing.ids;
              setClosing(null);
              closeTabs(ids);
            }}
            onCancel={() => {
              setClosing(null);
            }}
          />
        )}
      </header>
      {close.error !== null && <DismissibleError error={close.error} onDismiss={close.reset} />}
      {ordering.error !== null && <DismissibleError error={ordering.error} onDismiss={ordering.reset} />}
    </>
  );
}

function repositoryNameById(repositories: readonly RepositoryInfo[] | undefined, repoId: string): string {
  const repository = repositories?.find((candidate) => candidate.id === repoId);
  return repository === undefined ? repoId : repositoryTitle(repository);
}
