import { useQuery } from '@tanstack/react-query';
import { apiClient } from '../../lib/axios';
import { useAuth } from '../../providers/useAuth';
import type { WorkslipCustomerFeatureSnapshot } from '../../api/generated/models/workslipCustomerFeatureSnapshot';

const managementUrl = /^https:\/\/authy\.mrsoftware\.dk\/apps\/[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}\/organizations\/[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}\/features$/;

export function useCustomerFeatures() {
  const { user, isAuthenticated } = useAuth();
  const query = useQuery({
    queryKey: ['customer-features', user?.id, user?.organizationId],
    enabled: isAuthenticated && Boolean(user?.organizationId),
    queryFn: async ({ signal }) => {
      const value = await apiClient.get('/api/customer-features', { signal, skipGlobalErrorToast: true }) as unknown as WorkslipCustomerFeatureSnapshot;
      const revision = value?.revision;
      if (!value || value.organizationId !== user?.organizationId || typeof value.powerBiReporting !== 'boolean' ||
        !(typeof revision === 'number' && Number.isSafeInteger(revision) && revision >= 0 ||
          typeof revision === 'string' && /^(0|[1-9][0-9]*)$/.test(revision)) ||
        typeof value.managementUrl !== 'string' || !managementUrl.test(value.managementUrl))
        throw new Error('Customer module metadata is unavailable.');
      return value;
    },
    retry: false,
    staleTime: 0,
    gcTime: 0,
    refetchInterval: 15_000,
    refetchOnWindowFocus: 'always',
    refetchOnMount: 'always',
  });
  return { query, available: !query.isError && query.data?.organizationId === user?.organizationId && query.data?.powerBiReporting === true };
}
