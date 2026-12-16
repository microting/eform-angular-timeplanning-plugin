import { Component, Inject, OnInit, inject } from '@angular/core';
import {MAT_DIALOG_DATA, MatDialogRef, MatDialogTitle, MatDialogContent, MatDialogActions} from '@angular/material/dialog';
import { TimePlanningPnPayrollExportService } from '../../../../services';
import { IntectPushLineModel, IntectPushResultModel, PAYROLL_SYSTEM_INTECT } from '../../../../models';
import { ToastrService } from 'ngx-toastr';
import { saveAs } from 'file-saver';
import { format } from 'date-fns';
import {NgIf, NgFor, DatePipe} from '@angular/common';
import {FormsModule} from '@angular/forms';
import {TranslatePipe} from '@ngx-translate/core';
import {MatIcon} from '@angular/material/icon';
import {MatFormField, MatLabel, MatSuffix} from '@angular/material/form-field';
import {MatInput} from '@angular/material/input';
import {MatDatepicker, MatDatepickerInput, MatDatepickerToggle} from '@angular/material/datepicker';

export interface PayrollExportDialogData {
  cutoffDay: number;
  payrollSystem: number;
}

@Component({
  selector: 'app-payroll-export-dialog',
  imports: [NgIf, NgFor, DatePipe, FormsModule, TranslatePipe, MatIcon, MatFormField, MatLabel, MatSuffix, MatInput, MatDialogTitle, MatDialogContent, MatDialogActions, MatDatepicker, MatDatepickerInput, MatDatepickerToggle],
  templateUrl: './payroll-export-dialog.component.html',
})
export class PayrollExportDialogComponent implements OnInit {
  private payrollExportService = inject(TimePlanningPnPayrollExportService);
  private toastrService = inject(ToastrService);

  periodStart: Date;
  periodEnd: Date;
  preview: any = null;
  loading = false;
  exporting = false;
  alreadyExported = false;
  alreadyExportedDate: string = '';
  pushResult: IntectPushResultModel | null = null;
  pushLines: IntectPushLineModel[] = [];

  get isIntect(): boolean {
    return this.data.payrollSystem === PAYROLL_SYSTEM_INTECT;
  }

  constructor(
    public dialogRef: MatDialogRef<PayrollExportDialogComponent>,
    @Inject(MAT_DIALOG_DATA) public data: PayrollExportDialogData
  ) {}

  ngOnInit(): void {
    this.calculateDefaultPeriod();
    this.loadPreview();
  }

  private calculateDefaultPeriod(): void {
    const now = new Date();
    const cutoff = this.data.cutoffDay || 19;
    const currentMonth = now.getMonth();
    const currentYear = now.getFullYear();

    // Current cutoff date
    const currentCutoff = new Date(currentYear, currentMonth, cutoff);

    if (now > currentCutoff) {
      // We're past the cutoff this month: period is cutoff+1 of this month to cutoff of next month
      this.periodStart = new Date(currentYear, currentMonth, cutoff + 1);
      const nextMonth = currentMonth + 1;
      this.periodEnd = new Date(currentYear, nextMonth, cutoff);
    } else {
      // We're before the cutoff: period is cutoff+1 of last month to cutoff of this month
      const prevMonth = currentMonth - 1;
      this.periodStart = new Date(currentYear, prevMonth, cutoff + 1);
      this.periodEnd = new Date(currentYear, currentMonth, cutoff);
    }
  }

  loadPreview(): void {
    this.pushResult = null;
    this.pushLines = [];
    if (this.isIntect) {
      // The CSV preview does not apply to INTECT: lines are computed on the server at push time.
      return;
    }
    this.loading = true;
    const start = format(this.periodStart, 'yyyy-MM-dd');
    const end = format(this.periodEnd, 'yyyy-MM-dd');
    this.payrollExportService.preview(start, end).subscribe({
      next: (data) => {
        this.loading = false;
        if (data && data.success && data.model) {
          this.preview = data.model;
          this.alreadyExported = !!data.model.alreadyExportedAt;
          this.alreadyExportedDate = data.model.alreadyExportedAt || '';
        }
      },
      error: () => {
        this.loading = false;
      }
    });
  }

  onExport(): void {
    if (this.isIntect) {
      this.onPush();
      return;
    }
    this.exporting = true;
    const start = format(this.periodStart, 'yyyy-MM-dd');
    const end = format(this.periodEnd, 'yyyy-MM-dd');
    this.payrollExportService.exportPayroll(start, end).subscribe({
      next: (response) => {
        this.exporting = false;
        if (response.body) {
          const contentDisposition = response.headers.get('content-disposition');
          let filename = `payroll_${start}_${end}.csv`;
          if (contentDisposition) {
            const match = contentDisposition.match(/filename="?([^";\s]+)"?/);
            if (match) {
              filename = match[1];
            }
          }
          saveAs(response.body, filename);
          this.toastrService.success('Payroll export completed');
          this.dialogRef.close(true);
        }
      },
      error: () => {
        this.exporting = false;
        this.toastrService.error('Error exporting payroll');
      }
    });
  }

  onPush(): void {
    this.exporting = true;
    this.pushResult = null;
    this.pushLines = [];
    const start = format(this.periodStart, 'yyyy-MM-dd');
    const end = format(this.periodEnd, 'yyyy-MM-dd');
    this.payrollExportService.push(start, end).subscribe({
      next: (result) => {
        this.exporting = false;
        if (result && result.success && result.model) {
          this.pushResult = result.model;
          this.pushLines = (result.model.lines || []).filter((l) => l.outcome !== 'Unchanged');
        } else {
          this.toastrService.error(result?.message || 'Error sending to INTECT');
        }
      },
      error: () => {
        this.exporting = false;
        this.toastrService.error('Error sending to INTECT');
      }
    });
  }

  onCancel(): void {
    if (this.pushResult) {
      // Closing after a push refreshes the plannings (transferred flags changed).
      this.dialogRef.close(true);
    } else {
      this.dialogRef.close();
    }
  }
}
