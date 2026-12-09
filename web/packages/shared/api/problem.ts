export type Problem = {
  title?: string;
  detail?: string;
  code?: string;
  errors?: Record<string, string[]>;
  [extension: string]: unknown;
};

export const problemOf = (result: { error?: unknown }) => result.error as Problem | undefined;

function validationSummary(errors: Record<string, string[]> | undefined): string | null {
  if (!errors) return null;
  const messages: string[] = [];
  for (const list of Object.values(errors)) {
    if (!Array.isArray(list)) continue;
    for (const msg of list) {
      const trimmed = typeof msg === 'string' ? msg.trim() : '';
      if (trimmed && !messages.includes(trimmed)) messages.push(trimmed);
    }
  }
  return messages.length ? messages.join(' ') : null;
}

export function problemText(problem: Problem | undefined, fallback: string): string {
  if (!problem) return fallback;
  if (problem.detail) {
    return problem.title ? `${problem.title}. ${problem.detail}` : problem.detail;
  }
  const validation = validationSummary(problem.errors);
  if (validation) return validation;
  return problem.title || fallback;
}

export function problemTitle(error: unknown, fallback: string) {
  return (error as Problem | undefined)?.title ?? fallback;
}

export function fieldErrors(error: unknown): Record<string, string> {
  const problem = error as Problem | undefined;
  return Object.fromEntries(Object.entries(problem?.errors ?? {}).map(([k, v]) => [k, v[0]]));
}
