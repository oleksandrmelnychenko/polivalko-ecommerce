import { Fragment, memo } from "react";
import { getHighlightRanges } from "@polivalko/shared/lib/searchEngine";

export const HighlightText = memo(function HighlightText({ text, query }: { text: string; query: string }) {
  const trimmed = query.trim();
  if (!trimmed || !text) return <>{text}</>;
  const ranges = getHighlightRanges(text, trimmed);
  if (ranges.length === 0) return <>{text}</>;

  const parts: Array<{ text: string; mark: boolean; key: number }> = [];
  let cursor = 0;
  for (const range of ranges) {
    if (range.start > cursor) {
      parts.push({ text: text.slice(cursor, range.start), mark: false, key: cursor });
    }
    parts.push({ text: text.slice(range.start, range.end), mark: true, key: range.start });
    cursor = range.end;
  }
  if (cursor < text.length) {
    parts.push({ text: text.slice(cursor), mark: false, key: cursor });
  }

  return (
    <>
      {parts.map((part) =>
        part.mark ? (
          <mark key={part.key}>{part.text}</mark>
        ) : (
          <Fragment key={part.key}>{part.text}</Fragment>
        ),
      )}
    </>
  );
});
