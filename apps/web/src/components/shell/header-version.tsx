import { Link } from "react-router-dom";

import { useSystemReadinessQuery } from "../../lib/system/readiness-queries";

/** The Weir that is running, beside the main page's title; it leads to About, where updates are. */
export function HeaderVersion() {
  const version = useSystemReadinessQuery().data?.version;
  if (!version) return null;
  return (
    <Link
      to="/system?tab=about"
      className="mm-header__version"
      aria-label={`Weir version ${version}. Open About`}
      data-testid="header-version"
    >
      v{version}
    </Link>
  );
}
