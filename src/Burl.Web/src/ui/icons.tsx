import type { SVGProps } from 'react';

/** 16 px line icons (stroke 1.6, currentColor) per docs/design.md. */
function Icon({ children, ...props }: SVGProps<SVGSVGElement>) {
  return (
    <svg
      width="16"
      height="16"
      viewBox="0 0 16 16"
      fill="none"
      stroke="currentColor"
      strokeWidth="1.6"
      strokeLinecap="round"
      strokeLinejoin="round"
      aria-hidden="true"
      className="shrink-0"
      {...props}
    >
      {children}
    </svg>
  );
}

export function ChangesIcon() {
  return (
    <Icon>
      <path d="M3 2.5h7l3 3v8H3z" />
      <path d="M8 6v4M6 8h4M6 11.5h4" />
    </Icon>
  );
}

export function HistoryIcon() {
  return (
    <Icon>
      <circle cx="5" cy="3.5" r="1.5" />
      <circle cx="5" cy="12.5" r="1.5" />
      <circle cx="11" cy="6.5" r="1.5" />
      <path d="M5 5v6M11 8c0 2-6 1.5-6 3" />
    </Icon>
  );
}

export function FilesIcon() {
  return (
    <Icon>
      <path d="M2 3.5h4l1.5 1.5H14v8H2z" />
      <path d="M5 8h6M5 10.5h4" />
    </Icon>
  );
}

export function PlusIcon() {
  return (
    <Icon>
      <path d="M8 3v10M3 8h10" />
    </Icon>
  );
}

export function CloseIcon() {
  return (
    <Icon width="12" height="12">
      <path d="M4 4l8 8M12 4l-8 8" />
    </Icon>
  );
}

export function ClockIcon() {
  return (
    <Icon>
      <circle cx="8" cy="8" r="5.5" />
      <path d="M8 4.5V8l2.5 1.5" />
    </Icon>
  );
}

export function UndoIcon() {
  return (
    <Icon>
      <path d="M5.5 3 2.5 6l3 3M2.5 6H10a3.5 3.5 0 0 1 0 7H6" />
    </Icon>
  );
}

export function FolderIcon() {
  return (
    <Icon>
      <path d="M2 4.5V12.5h12V6H8L6.5 4.5z" />
    </Icon>
  );
}

export function SunIcon() {
  return (
    <Icon>
      <circle cx="8" cy="8" r="3" />
      <path d="M8 1.5v1.5M8 13v1.5M1.5 8H3M13 8h1.5M3.4 3.4l1 1M11.6 11.6l1 1M3.4 12.6l1-1M11.6 4.4l1-1" />
    </Icon>
  );
}

export function MoonIcon() {
  return (
    <Icon>
      <path d="M13 9.5A5.5 5.5 0 0 1 6.5 3a5.5 5.5 0 1 0 6.5 6.5z" />
    </Icon>
  );
}

export function MonitorIcon() {
  return (
    <Icon>
      <rect x="2" y="3" width="12" height="8" rx="1" />
      <path d="M6 14h4M8 11v3" />
    </Icon>
  );
}

/** The knot monogram (design/icon.svg, served as the favicon) at 16 px. */
export function AppIcon() {
  return <img src="/favicon.svg" width="16" height="16" alt="" />;
}

export function ArrowUpIcon() {
  return (
    <Icon>
      <path d="M8 13V3M4 7l4-4 4 4" />
    </Icon>
  );
}

export function ArrowDownIcon() {
  return (
    <Icon>
      <path d="M8 3v10M4 9l4 4 4-4" />
    </Icon>
  );
}

export function ExternalIcon() {
  return (
    <Icon>
      <path d="M9.5 2.5h4v4M13.5 2.5 7.5 8.5" />
      <path d="M11.5 9.5v4h-9v-9h4" />
    </Icon>
  );
}

export function BranchesIcon() {
  return (
    <Icon>
      <path d="M2.5 2.5h5.5l5.5 5.5-5.5 5.5-5.5-5.5z" />
      <circle cx="5.5" cy="5.5" r="1" />
    </Icon>
  );
}

export function StashesIcon() {
  return (
    <Icon>
      <path d="M2.5 9.5 8 12.5l5.5-3" />
      <path d="M2.5 6.5 8 9.5l5.5-3L8 3.5z" />
    </Icon>
  );
}

export function CompareIcon() {
  return (
    <Icon>
      <rect x="2" y="2.5" width="5" height="11" rx="1" />
      <rect x="9" y="2.5" width="5" height="11" rx="1" />
      <path d="M4.5 6h0M11.5 6h0M4.5 9h0M11.5 10h0" />
    </Icon>
  );
}

export function PullRequestIcon() {
  return (
    <Icon>
      <circle cx="4.5" cy="3.5" r="1.5" />
      <circle cx="4.5" cy="12.5" r="1.5" />
      <circle cx="11.5" cy="12.5" r="1.5" />
      <path d="M4.5 5v6M11.5 11V6.5a2 2 0 0 0-2-2H7.5M9 3 7.5 4.5 9 6" />
    </Icon>
  );
}

export function OptionsIcon() {
  return (
    <Icon>
      <path d="M2 4.5h6M12 4.5h2M2 11.5h2M8 11.5h6" />
      <circle cx="10" cy="4.5" r="1.75" />
      <circle cx="6" cy="11.5" r="1.75" />
    </Icon>
  );
}

export function SettingsIcon() {
  return (
    <Icon strokeWidth="1.4">
      <circle cx="8" cy="8" r="2" />
      <path d="M6.9 1.8h2.2l.4 1.7 1.2.7 1.7-.5 1.1 1.9-1.3 1.2v1.4l1.3 1.2-1.1 1.9-1.7-.5-1.2.7-.4 1.7H6.9l-.4-1.7-1.2-.7-1.7.5-1.1-1.9 1.3-1.2V6.8l-1.3-1.2 1.1-1.9 1.7.5 1.2-.7z" />
    </Icon>
  );
}

export function BranchIcon({ size = 16 }: { size?: number }) {
  return (
    <Icon width={size} height={size}>
      <circle cx="4.5" cy="3.5" r="1.5" />
      <circle cx="4.5" cy="12.5" r="1.5" />
      <circle cx="11.5" cy="5" r="1.5" />
      <path d="M4.5 5v6M11.5 6.5c0 2.5-7 1.5-7 4" />
    </Icon>
  );
}

export function FetchIcon({ size = 16 }: { size?: number }) {
  return (
    <Icon width={size} height={size}>
      <path d="M13 7A5 5 0 0 0 4 5L2.5 6.5M2.5 3v3.5H6M3 9a5 5 0 0 0 9 2l1.5-1.5M13.5 13V9.5H10" />
    </Icon>
  );
}

export function PullIcon({ size = 16 }: { size?: number }) {
  return (
    <Icon width={size} height={size}>
      <path d="M8 2v8M4.5 6.5 8 10l3.5-3.5M3 13.5h10" />
    </Icon>
  );
}

export function PushIcon({ size = 16 }: { size?: number }) {
  return (
    <Icon width={size} height={size}>
      <path d="M8 10V2M4.5 5.5 8 2l3.5 3.5M3 13.5h10" />
    </Icon>
  );
}
