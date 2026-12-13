"use client";

import Link from "next/link";
import { useState, type ComponentProps } from "react";

// A long list should not prefetch every visible route when the browser becomes idle.
// Touch scrolling also enters links, so only hover-capable pointers and focus opt in.
export default function IdleLink({ prefetch, onPointerEnter, onFocus, ...props }: ComponentProps<typeof Link>) {
  const [intent, setIntent] = useState(false);
  return (
    <Link
      {...props}
      prefetch={intent || prefetch === true ? prefetch : false}
      onPointerEnter={(event) => {
        onPointerEnter?.(event);
        if (prefetch !== false && event.pointerType === "mouse") setIntent(true);
      }}
      onFocus={(event) => {
        onFocus?.(event);
        if (prefetch !== false) setIntent(true);
      }}
    />
  );
}
