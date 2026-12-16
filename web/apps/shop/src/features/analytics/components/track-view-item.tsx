"use client";

import { useEffect } from "react";
import { trackPixel } from "../lib/meta-pixel";
import { track, type AnalyticsItem } from "../lib/track";

export function TrackViewItem({ item }: { item: AnalyticsItem }) {
  useEffect(() => {
    const params = { currency: "UAH", value: item.price, items: [item] };
    track("view_item", params);
    // The visitor may opt in while the product is already on screen.
    const onReady = () => trackPixel("view_item", params);
    window.addEventListener("pv-pixel-ready", onReady);
    return () => window.removeEventListener("pv-pixel-ready", onReady);
  }, [item]);
  return null;
}
