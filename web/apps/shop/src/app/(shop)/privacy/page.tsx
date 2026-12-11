import type { Metadata } from "next";
import { InfoPage, pageMetadata } from "@/features/content/server";

export function generateMetadata(): Promise<Metadata> {
  return pageMetadata("privacy", "Політика конфіденційності");
}

export default function PrivacyPage() {
  return <InfoPage slug="privacy" title="Політика конфіденційності" layout="privacy" />;
}
