import {
  CalendarPlus,
  ChevronLeft,
  Download,
  History,
  Info,
  MessageSquare,
  MessageSquareReply,
  MonitorSmartphone,
  Moon,
  Pencil,
  Phone,
  PhoneIncoming,
  PhoneMissed,
  PhoneOutgoing,
  Plus,
  Search,
  Settings,
  SquareArrowOutUpRight,
  Star,
  Sun,
  Trash2,
  Users,
  Video,
  X,
  type LucideIcon,
  Paperclip,
} from 'lucide-react';

/** The icons of the client, from Lucide. The style sheet sets their size and line. */
const icons = {
  users: Users,
  messages: MessageSquare,
  history: History,
  devices: MonitorSmartphone,
  settings: Settings,
  sun: Sun,
  moon: Moon,
  search: Search,
  audio: Phone,
  video: Video,
  calendar: CalendarPlus,
  star: Star,
  outgoing: PhoneOutgoing,
  incoming: PhoneIncoming,
  missed: PhoneMissed,
  info: Info,
  back: ChevronLeft,
  external: SquareArrowOutUpRight,
  plus: Plus,
  close: X,
  reply: MessageSquareReply,
  edit: Pencil,
  delete: Trash2,
  download: Download,
  attach: Paperclip,
} satisfies Record<string, LucideIcon>;

export type IconName = keyof typeof icons;

export function Icon({ name }: { name: IconName }) {
  const Shown = icons[name];
  return <Shown className="symbol" aria-hidden="true" />;
}
