export const PAYROLL_SYSTEM_INTECT = 3;

export const INTECT_TEST_URL = 'https://api.testintect.app/';
export const INTECT_PRODUCTION_URL = 'https://api.intect.app/';

export interface PayrollIntegrationSettingsModel {
  payrollSystem: number;
  cutoffDay: number;
  apiBaseUrl?: string | null;
  apiKey?: string | null;
  /** Input only: blank keeps the stored secret. Never returned by GET. */
  apiSecret?: string | null;
  /** Output only: true when a secret is stored. */
  hasApiSecret?: boolean;
  externalCompanyId?: number | null;
}
