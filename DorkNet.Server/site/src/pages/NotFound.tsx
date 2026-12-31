import { Link } from 'react-router';

export function NotFound() {
  return (
    <div className="card max-w-lg p-5">
      <h1>Page not found</h1>
      <p className="mb-4 mt-1 text-ink-400">The page you were looking for doesn't exist on this server.</p>
      <Link to="/" className="btn-primary">Go home</Link>
    </div>
  );
}
