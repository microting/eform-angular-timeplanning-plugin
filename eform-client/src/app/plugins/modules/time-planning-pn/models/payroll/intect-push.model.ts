export type IntectPushOutcome = 'Sent' | 'Updated' | 'Deleted' | 'Unchanged' | 'Skipped' | 'Failed';

export interface IntectPushLineModel {
  sdkSiteId: number;
  workerName: string;
  date: string;
  payCode: string;
  hours: number;
  outcome: IntectPushOutcome;
  reason: string | null;
}

export interface IntectPushResultModel {
  sent: number;
  updated: number;
  deleted: number;
  unchanged: number;
  skipped: number;
  failed: number;
  lines: IntectPushLineModel[];
}
