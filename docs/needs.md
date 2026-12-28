# What the support desk must do

Written before looking at Ekin's options, so the product decides and the template has to fit.

Help Desk is a support desk sold to small companies as a service (SaaS). Each company that signs
up gets its own desk: its customers write in, its team answers. Think of a 5 to 20 person software
or hardware company that has outgrown a shared inbox.

## Who uses it

- **Customers** of a company. They have no account. They open a ticket from the company's public
  help page with their name, email, a subject, a message and optional files. They get an email with
  a private link to the ticket, where they can read replies, answer and add files.
- **Agents** of a company. They sign in, see the queue, take tickets, reply, write internal notes
  that customers never see, change status and priority, and attach files.
- **Admins** of a company. Everything an agent does, plus invite and remove team members, change
  roles, edit the help page, and choose a paid plan.
- **The company's owner** (the person who signed up). An admin who also cannot be removed and is
  the one who pays.

## Must have

1. **Several companies, fully apart.** Anyone can sign up a company. No user, query, file, event
   or email of one company may ever reach another. A person can belong to more than one company.
2. **Roles.** Owner, admin, agent. Checked on the server for every action.
3. **Tickets.** Number per company (#1, #2, ...), subject, customer, status (open, pending on
   customer, solved, closed), priority (low, normal, high, urgent), assignee, a conversation of
   public replies and internal notes, created and updated times. Filter by status, assignee and
   priority; search subject and customer.
4. **Files.** Customers and agents attach files to messages (screenshots, logs, PDFs). Size and type
   limits; files are served only to people allowed to see that ticket; a customer never sees
   attachments on internal notes. Storage counts against the plan.
5. **Live updates.** An agent's queue and an open ticket update by themselves when a customer
   writes, another agent replies or a ticket is assigned. No refresh needed. Only people of that
   company get the events.
6. **Email.** The customer gets an email when the ticket is opened and on every public reply, with
   the private link. Agents get an email when a ticket is assigned to them. Sending must not slow
   the request and must not send twice.
7. **Paid plans with simulated payment.** Free: 2 agents, 100 tickets a month, 50 MB of files.
   Team: 10 agents, unlimited tickets, 2 GB, 19 per agent seat a month. Business: unlimited agents,
   20 GB, 49 per seat. Limits are enforced on the server with a clear error that says which limit
   was hit. Upgrade and downgrade from the admin page; the payment is simulated (no card is
   charged), but it goes through the same steps a real provider would: checkout, a confirmation
   event, the plan changes.
8. **Auto-close.** Solved tickets with no answer for 7 days are closed by a scheduled job.
9. **History.** Who changed status, priority or assignee and when, shown in the ticket.
10. **Security basics.** Rate limits on the public form, no access to another company's ticket by
    guessing an id or number, the customer link is a secret that is stored hashed, and an unknown
    link answers 404.

## Nice to have (left out unless free)

Canned replies, SLA timers, satisfaction rating, incoming email to ticket, a knowledge base,
custom fields, reports. Real payment provider (the plan says simulated).

## Out of scope

Chat widget, phone, social channels, AI answers, mobile apps.

## Non-functional

- Runs as one container plus a database for a real deployment, scales to a few instances later.
- Tryable in one command: every visitor gets their own copy and nothing they do is seen by others.
- The web page is simple and plain. The back end is what is being tested.
