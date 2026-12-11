import {
  LayoutDashboard,
  Bot,
  Bell,
  Check,
  CheckCheck,
  Trash2,
  Pencil,
  Pentagon,
  Scissors,
  Combine,
  Move,
  RotateCw,
  Spline,
  Undo2,
  Redo2,
  Magnet,
  Map as MapIcon,
  SquareDashedMousePointer,
  Send,
  Sparkles,
  Printer,
  Filter,
  History,
  Link2,
  Eye,
  EyeOff,
  AlertTriangle,
  RefreshCw,
  ShieldCheck,
  ChevronDown,
  ChevronRight,
  Compass,
  MapPin,
  FileText,
  Upload,
  Download,
  Search,
  Layers,
  Crosshair,
  Ruler,
  Maximize2,
  PanelLeft,
  X,
  Menu,
  Plus,
  Minus,
  Sun,
  Moon,
  Languages,
  LogOut,
  MessageSquare,
  User,
  ClipboardCheck,
  Building2,
  FolderArchive,
  MousePointer2,
  Pin,
  Copy,
  Square,
  SlidersHorizontal,
  ArrowUpDown,
  ExternalLink,
  Activity,
  type LucideIcon,
} from "lucide-react";

const iconMap = {
  editor: Pencil,
  office: Building2,
  review: ClipboardCheck,
  admin: ShieldCheck,
  planning: Compass,
  board: Layers,
  dashboard: LayoutDashboard,
  assistant: Bot,
  account: User,
  messages: MessageSquare,
  logout: LogOut,
  language: Languages,
  sun: Sun,
  moon: Moon,
  plus: Plus,
  minus: Minus,
  fit: Maximize2,
  panel: PanelLeft,
  close: X,
  menu: Menu,
  layers: Layers,
  target: Crosshair,
  ruler: Ruler,
  area: Pentagon,
  search: Search,
  file: FileText,
  download: Download,
  upload: Upload,
  bell: Bell,
  check: Check,
  checkAll: CheckCheck,
  trash: Trash2,
  edit: Pencil,
  polygon: Pentagon,
  split: Scissors,
  merge: Combine,
  move: Move,
  rotate: RotateCw,
  vertex: Spline,
  undo: Undo2,
  redo: Redo2,
  snap: Magnet,
  basemap: MapIcon,
  box: SquareDashedMousePointer,
  select: MousePointer2,
  send: Send,
  sparkles: Sparkles,
  printer: Printer,
  filter: Filter,
  history: History,
  link: Link2,
  eye: Eye,
  eyeOff: EyeOff,
  alert: AlertTriangle,
  refresh: RefreshCw,
  shield: ShieldCheck,
  chevronDown: ChevronDown,
  chevronRight: ChevronRight,
  compass: Compass,
  mapPin: MapPin,
  archive: FolderArchive,
  pin: Pin,
  copy: Copy,
  stop: Square,
  sliders: SlidersHorizontal,
  sort: ArrowUpDown,
  external: ExternalLink,
  activity: Activity,
} satisfies Record<string, LucideIcon>;

export type IconName = "logo" | keyof typeof iconMap;

export function Icon({ name, size = 19, className }: { name: IconName; size?: number; className?: string }) {
  if (name === "logo") {
    return (
      <svg
        width={size}
        height={size}
        viewBox="0 0 24 24"
        fill="none"
        stroke="currentColor"
        strokeWidth="1.9"
        strokeLinecap="round"
        strokeLinejoin="round"
        className={className}
        aria-hidden="true"
      >
        <path d="M12 2.5 21.5 8v8L12 21.5 2.5 16V8L12 2.5Z" />
        <path d="M12 2.5v19M2.5 8l9.5 5.5L21.5 8" />
        <circle cx="12" cy="13.5" r="2" fill="currentColor" stroke="none" />
      </svg>
    );
  }
  const Component = iconMap[name];
  return <Component size={size} strokeWidth={1.85} className={className} aria-hidden="true" />;
}
