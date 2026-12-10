export interface IntectEmploymentOptionModel {
  userEmploymentId: number;
  fullName: string;
}

export interface IntectEmployeeMatchModel {
  sdkSiteId: number;
  workerName: string;
  currentUserEmploymentId: number | null;
  suggestedUserEmploymentId: number | null;
  ambiguous: boolean;
  options: IntectEmploymentOptionModel[];
}

export interface IntectEmployeeMatchUpdateModel {
  sdkSiteId: number;
  userEmploymentId: number | null;
}
