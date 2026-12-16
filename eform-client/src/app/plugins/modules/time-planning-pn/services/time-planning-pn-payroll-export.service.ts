import { Injectable } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable } from 'rxjs';
import { OperationDataResult, OperationResult } from 'src/app/common/models';
import { ApiBaseService } from 'src/app/common/services';
import {
  IntectEmployeeMatchModel,
  IntectEmployeeMatchUpdateModel,
  IntectPushResultModel,
} from '../models/payroll';

@Injectable()
export class TimePlanningPnPayrollExportService {
  constructor(private apiBaseService: ApiBaseService, private http: HttpClient) {}

  preview(start: string, end: string): Observable<OperationDataResult<any>> {
    return this.apiBaseService.get(`api/time-planning-pn/payroll/preview?start=${start}&end=${end}`);
  }

  exportPayroll(periodStart: string, periodEnd: string) {
    return this.http.post(`api/time-planning-pn/payroll/export`,
      { periodStart, periodEnd },
      { responseType: 'blob', observe: 'response' });
  }

  push(periodStart: string, periodEnd: string): Observable<OperationDataResult<IntectPushResultModel>> {
    return this.apiBaseService.post('api/time-planning-pn/payroll/push', { periodStart, periodEnd });
  }

  testIntectConnection(): Observable<OperationResult> {
    return this.apiBaseService.get('api/time-planning-pn/payroll/intect/test-connection');
  }

  getIntectEmployeeMatches(): Observable<OperationDataResult<IntectEmployeeMatchModel[]>> {
    return this.apiBaseService.get('api/time-planning-pn/payroll/intect/employee-matches');
  }

  updateIntectEmployeeMatches(matches: IntectEmployeeMatchUpdateModel[]): Observable<OperationResult> {
    return this.apiBaseService.put('api/time-planning-pn/payroll/intect/employee-matches', matches);
  }
}
