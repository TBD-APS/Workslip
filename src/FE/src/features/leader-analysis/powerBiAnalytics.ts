import { useQuery } from '@tanstack/react-query';
import { apiClient } from '../../lib/axios';
import { useAuth } from '../../providers/useAuth';

export type AnalyticsJob = { jobId: string; status: string; createdDate: string; reportDate?: string | null };
export type AnalyticsResponse = {
  generatedAtUtc: string;
  employees: Array<{ userId: string; employee: string; role: string }>;
  workHours: Array<{ userId: string; hours: number; billableAmount: number | null }>;
  jobs: AnalyticsJob[];
  customers: Array<{ customerId: string; customer: string; createdDate: string }>;
};

// Three report panels share one scoped request and its cancellation/error state.
export function usePowerBiAnalytics() {
  const { user } = useAuth();
  return useQuery({
    queryKey: ['power-bi', 'overview', 'analytics', user?.id, user?.organizationId],
    queryFn: async ({ signal }) => await apiClient.get('/api/worksheets/all/report/power-bi/data?historyMonths=24',
      { signal, skipGlobalErrorToast: true }) as unknown as AnalyticsResponse,
    enabled: Boolean(user?.id && user?.organizationId),
    retry: false,
    staleTime: 15_000,
    gcTime: 0,
    refetchInterval: 30_000,
    refetchOnWindowFocus: true,
  });
}
