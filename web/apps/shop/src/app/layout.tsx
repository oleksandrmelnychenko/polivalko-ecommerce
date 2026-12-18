import type { Metadata, Viewport } from "next";
import { connection } from "next/server";
import { Suspense } from "react";
import { ConsentPlacement, GoogleAnalytics, MicrosoftClarity, MetaPixel } from "@/features/analytics";
import { defaultOpenGraph, SITE_NAME, siteUrl } from "@/features/seo";
import { getSeller } from "@/features/content/server";
import "./globals.css";

async function Marketing() {
  await connection();
  const seller = await getSeller().catch(() => null);
  return seller?.metaPixelId ? <MetaPixel id={seller.metaPixelId} /> : null;
}

export const metadata: Metadata = {
  metadataBase: new URL(siteUrl()),
  applicationName: SITE_NAME,
  title: {
    default: "Poli-Valko: товари для саду, городу й дому",
    template: `%s | ${SITE_NAME}`,
  },
  description: "Товари для саду, городу й дому: полив, інструмент, садова техніка. Доставка Новою поштою по Україні або самовивіз з магазину.",
  openGraph: defaultOpenGraph,
  twitter: { card: "summary", images: defaultOpenGraph.images },
  formatDetection: { telephone: false, email: false, address: false },
  robots: {
    index: true,
    follow: true,
    googleBot: { index: true, follow: true, "max-image-preview": "large", "max-snippet": -1, "max-video-preview": -1 },
  },
  verification: process.env.NEXT_PUBLIC_GSC_VERIFICATION ? { google: process.env.NEXT_PUBLIC_GSC_VERIFICATION } : undefined,
};

export const viewport: Viewport = { themeColor: "#ffffff" };

export default function RootLayout({ children }: LayoutProps<"/">) {
  return (
    <html lang="uk" data-scroll-behavior="smooth">
      <body>
        <a href="#main" className="skip-link">
          Перейти до вмісту
        </a>
        <ConsentPlacement>
          {children}
          <Suspense fallback={null}><Marketing /></Suspense>
        </ConsentPlacement>
        <Suspense fallback={null}>
          <GoogleAnalytics />
          <MicrosoftClarity />
        </Suspense>
      </body>
    </html>
  );
}
