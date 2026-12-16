import { Component, OnInit, inject } from '@angular/core';
import { MatDialogRef, MatDialogTitle, MatDialogContent, MatDialogActions } from '@angular/material/dialog';
import { NgIf, NgFor } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { TranslatePipe } from '@ngx-translate/core';
import { ToastrService } from 'ngx-toastr';
import { MatCheckbox } from '@angular/material/checkbox';
import { MtxSelect } from '@ng-matero/extensions/select';
import { TimePlanningPnPayrollExportService } from '../../../../services';
import { IntectEmployeeMatchModel, IntectEmployeeMatchUpdateModel } from '../../../../models';

export interface IntectEmployeeMatchRow {
  match: IntectEmployeeMatchModel;
  selected: number | null;
  confirmed: boolean;
}

@Component({
  selector: 'app-intect-employee-match-dialog',
  imports: [NgIf, NgFor, FormsModule, TranslatePipe, MatCheckbox, MtxSelect, MatDialogTitle, MatDialogContent, MatDialogActions],
  templateUrl: './intect-employee-match-dialog.component.html',
})
export class IntectEmployeeMatchDialogComponent implements OnInit {
  private payrollExportService = inject(TimePlanningPnPayrollExportService);
  private toastrService = inject(ToastrService);
  public dialogRef = inject<MatDialogRef<IntectEmployeeMatchDialogComponent>>(MatDialogRef);

  rows: IntectEmployeeMatchRow[] = [];
  loading = false;
  saving = false;

  ngOnInit(): void {
    this.loadMatches();
  }

  loadMatches(): void {
    this.loading = true;
    this.payrollExportService.getIntectEmployeeMatches().subscribe({
      next: (result) => {
        this.loading = false;
        if (result && result.success && result.model) {
          this.rows = result.model.map((match) => this.toRow(match));
        } else if (result && !result.success) {
          this.toastrService.error(result.message);
        }
      },
      error: () => {
        this.loading = false;
      },
    });
  }

  /**
   * An existing id is kept as the selection. A unique suggestion is preselected but never
   * confirmed. An ambiguous row gets no preselection at all. Nothing is confirmed up front.
   */
  private toRow(match: IntectEmployeeMatchModel): IntectEmployeeMatchRow {
    let selected: number | null = null;
    if (match.currentUserEmploymentId != null) {
      selected = match.currentUserEmploymentId;
    } else if (!match.ambiguous && match.suggestedUserEmploymentId != null) {
      selected = match.suggestedUserEmploymentId;
    }
    return { match, selected, confirmed: false };
  }

  onSelectionChange(row: IntectEmployeeMatchRow): void {
    row.confirmed = row.selected !== row.match.currentUserEmploymentId;
  }

  /** Rows that will be sent: confirmed and different from what is stored. */
  get changedRows(): IntectEmployeeMatchRow[] {
    return this.rows.filter((r) => r.confirmed && r.selected !== r.match.currentUserEmploymentId);
  }

  onSave(): void {
    const payload: IntectEmployeeMatchUpdateModel[] = this.changedRows.map((r) => ({
      sdkSiteId: r.match.sdkSiteId,
      userEmploymentId: r.selected,
    }));
    if (payload.length === 0) {
      this.dialogRef.close();
      return;
    }
    this.saving = true;
    this.payrollExportService.updateIntectEmployeeMatches(payload).subscribe({
      next: (result) => {
        this.saving = false;
        if (result && result.success) {
          this.dialogRef.close(true);
        } else {
          this.toastrService.error(result?.message);
        }
      },
      error: () => {
        this.saving = false;
      },
    });
  }

  onCancel(): void {
    this.dialogRef.close();
  }
}
