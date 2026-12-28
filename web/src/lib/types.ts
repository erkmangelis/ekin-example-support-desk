// The API's shapes, as the desk endpoints answer them.

export interface SampleAccount { email: string; name: string; description: string }
export interface DemoEmail { id: string; sentAt: string; to: string; subject: string; textBody: string; htmlBody: string }

export interface Desk { organizationId: string; name: string; slug: string; greeting: string | null; role: string }
export interface HelpPage { slug: string; name: string; greeting: string | null; maxFiles: number; maxFileBytes: number; allowedTypes: string[] }
export interface Attachment { id: string; fileName: string; contentType: string; size: number }
export interface Message { id: string; author: 'customer' | 'agent' | 'system'; authorName: string; body: string; internal: boolean; createdAt: string; attachments: Attachment[] }
export interface CustomerTicket { desk: string; number: number; subject: string; status: string; openedAt: string; customerName: string; messages: Message[] }
export interface AgentRef { userId: string; name: string }
export interface TicketSummary { id: string; number: number; subject: string; customerName: string; customerEmail: string; status: string; priority: string; assignee: AgentRef | null; openedAt: string; lastActivityAt: string; messages: number }
export interface HistoryEntry { at: string; actorName: string | null; field: string; from: string | null; to: string | null }
export interface Ticket extends Omit<TicketSummary, 'messages'> { version: number; messages: Message[]; history: HistoryEntry[] }
export interface Page<T> { items: T[]; page: number; pageSize: number; totalCount: number }
export interface Counts { open: number; pending: number; solved: number; closed: number; mine: number; unassigned: number }
export interface TeamMember { userId: string; name: string; email: string; role: string; joinedAt: string }

export interface Plan { id: string; name: string; features: string[]; limits: Record<string, number>; purchasable: boolean; pricePerSeat: number; currency: string }
export interface Usage { meter: string; used: number; limit: number | null; monthly: boolean }
export interface Billing { plan: Plan; status: string; provider: string | null; currentPeriodEnd: string | null; cancelAtPeriodEnd: boolean; usage: Usage[] }
export interface Checkout { id: string; url: string; planId: string; seats: number; amount: number; currency: string }
export interface ProviderCheckout { id: string; organization: string; planName: string; seats: number; pricePerSeat: number; amount: number; currency: string; completed: boolean }
