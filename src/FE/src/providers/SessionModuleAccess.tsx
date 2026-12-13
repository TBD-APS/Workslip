import { useQuery } from '@tanstack/react-query';
import type { ReactNode } from 'react';
import { apiClient } from '../lib/axios';
import { ModuleAccessProvider } from './moduleAccess/ModuleAccessProvider';
import { isModuleKey } from './moduleAccess/moduleKeys';
import { useAuth } from './useAuth';

/**
 * Reads the signed-in organisation's module list. A failed read keeps every module
 * visible. An explicit list is what the shop writes, so KLS, inventory and automations
 * stay hidden there. The server still decides.
 */
export function SessionModuleAccess({ children }: { children: ReactNode }) {
  const { isAuthenticated } = useAuth();
  const query = useQuery({
    queryKey: ['workslip-modules'],
    enabled: isAuthenticated,
    queryFn: async () => {
      const response = await apiClient.get<{ modules?: unknown }>('/api/auth/modules', {
        skipGlobalErrorToast: true,
      });
      const modules = response.data?.modules;
      if (!Array.isArray(modules)) return 'all' as const;
      return new Set(modules.filter(isModuleKey));
    },
  });

  const enabled = !isAuthenticated || query.isError || query.data === undefined ? 'all' : query.data;
  return (
    <ModuleAccessProvider enabled={enabled} isLoading={isAuthenticated && query.isPending}>
      {children}
    </ModuleAccessProvider>
  );
}
