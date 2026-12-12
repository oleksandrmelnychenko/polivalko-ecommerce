"use client";

import { ProfileCircleIcon } from "@polivalko/shared/ui/icons";
import { useCustomer } from "../hooks/use-customer";
import { loginHref } from "../lib/login-href";

/**
 * Uses a full document navigation (<a href>) rather than SPA <Link> so third-party analytics
 * scripts loaded on public pages (GA4 / Clarity) are unloaded cleanly before entering /account/*.
 */
export function AccountButton() {
  const { status } = useCustomer();
  return (
    <a href={status === "guest" ? loginHref("/account") : "/account"} className="icon-btn icon-btn--chrome account-button" aria-label="Особистий кабінет">
      <ProfileCircleIcon />
      {status === "signedIn" && <span className="account-button__dot" aria-hidden="true" />}
    </a>
  );
}
