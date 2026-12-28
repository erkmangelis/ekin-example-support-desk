import { useEffect, useState } from 'react';
import { api, ApiError } from '../lib/api';
import { capital, when } from '../lib/format';
import type { Desk, TeamMember } from '../lib/types';
import { useToast } from '../ui/Toast';

/** The desk's people. Owners and admins invite by email, through Ekin's organization invitations. */
export function TeamPage({ desk }: { desk: Desk }) {
  const toast = useToast();
  const [team, setTeam] = useState<TeamMember[] | null>(null);
  const [email, setEmail] = useState('');
  const [role, setRole] = useState('member');
  const [error, setError] = useState<string | null>(null);
  const manages = desk.role === 'owner' || desk.role === 'admin';

  const load = () => api<TeamMember[]>('/v1/desk/team').then(setTeam, () => setTeam([]));
  useEffect(() => { void load(); }, []);

  const invite = async (event: React.FormEvent) => {
    event.preventDefault();
    setError(null);
    try {
      await api(`/v1/organizations/${desk.organizationId}/invitations`, { method: 'POST', json: { email, role } });
      setEmail('');
      toast(`Invitation sent to ${email}`);
    } catch (e) {
      setError((e as ApiError).message);
    }
  };

  return (
    <div className="stack">
      <h1>Team</h1>
      <div className="card">
        <table className="table">
          <thead><tr><th>Name</th><th>Email</th><th>Role</th><th>Joined</th></tr></thead>
          <tbody>
            {(team ?? []).map((member) => (
              <tr key={member.userId}><td>{member.name}</td><td className="muted">{member.email}</td><td>{member.role === 'member' ? 'Agent' : capital(member.role)}</td><td className="faint small">{when(member.joinedAt)}</td></tr>
            ))}
          </tbody>
        </table>
      </div>
      {manages && (
        <form className="card pad stack" onSubmit={invite}>
          <h3>Invite someone</h3>
          <div className="row wrap">
            <input className="input grow" type="email" placeholder="name@company.com" value={email} onChange={(e) => setEmail(e.target.value)} aria-label="Email" required />
            <select className="input" value={role} onChange={(e) => setRole(e.target.value)} aria-label="Role">
              <option value="member">Agent</option><option value="admin">Admin</option>
            </select>
            <button type="submit" className="btn primary">Send invitation</button>
          </div>
          <p className="faint small">Agents work tickets. Admins also change the desk and invite people. Your plan decides how many seats you have.</p>
          {error && <div className="notice error" role="alert">{error}</div>}
        </form>
      )}
    </div>
  );
}
