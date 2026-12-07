"use client";

import { useCallback, useEffect, useEffectEvent, useState } from "react";
import { useCustomer, withActiveSession } from "@/features/customer";

type Loaded<T> = { key: string; owner: string; version: number; data?: T; status: number };

export function useAccountData<T>(
  key: string,
  load: (signal: AbortSignal) => Promise<{ data?: T; response: Response }>,
) {
  const owner = useCustomer().me?.id;
  const [state, setState] = useState<Loaded<T> | null>(null);
  const [version, setVersion] = useState(0);
  const fetchData = useEffectEvent(load);
  const reload = useCallback(() => setVersion((v) => v + 1), []);

  useEffect(() => {
    if (!owner) return;
    const controller = new AbortController();
    void withActiveSession(() => fetchData(controller.signal), owner).then(
      ({ data, response }) => {
        if (!controller.signal.aborted) setState({ key, owner, version, data, status: response.status });
      },
      () => {
        if (!controller.signal.aborted) setState({ key, owner, version, status: 0 });
      },
    );
    return () => {
      controller.abort();
    };
  }, [key, owner, version]);

  const current = state?.key === key && state.owner === owner && state.version === version ? state : null;
  return {
    owner,
    data: current?.data,
    loading: !current,
    failed: current !== null && current.data === undefined,
    notFound: current?.status === 404,
    reload,
  };
}
