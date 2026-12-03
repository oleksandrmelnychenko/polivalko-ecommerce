import type { Problem } from '@/shared/api/problem'

/** The server recomputes both the amount and the remaining units when accepting a refund. */
export function refundAvailabilityChanged(problem: Problem | undefined): boolean {
  return problem?.code === 'ordering.refund_not_available'
    || problem?.code === 'ordering.refund_limit'
    || problem?.code === 'ordering.concurrent_update'
    || Boolean(problem?.errors?.lines?.length)
}

export function refundConfirmationPending(status: number, problem: Problem | undefined, retry: boolean): boolean {
  return problem?.code === 'idempotency.in_progress' || status >= 500 || status === 408
    || (retry && [401, 403, 429].includes(status))
}
