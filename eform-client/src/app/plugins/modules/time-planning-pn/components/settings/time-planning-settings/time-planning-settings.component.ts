import {Component, OnDestroy, OnInit,
  inject
} from '@angular/core';
import {Subscription} from 'rxjs';
import {TimePlanningPnPayrollExportService, TimePlanningPnSettingsService} from '../../../services';
import {
  INTECT_PRODUCTION_URL, INTECT_TEST_URL, PAYROLL_SYSTEM_INTECT,
  PayrollIntegrationSettingsModel, TimePlanningSettingsModel
} from '../../../models';
import {MatDialog} from '@angular/material/dialog';
import {ToastrService} from 'ngx-toastr';
import {IntectEmployeeMatchDialogComponent} from '../../plannings/time-planning-actions/intect-employee-match/intect-employee-match-dialog.component';
import {selectCurrentUserIsFirstUser} from 'src/app/state';
import {Store} from '@ngrx/store';
import {NgIf, NgFor} from '@angular/common';
import {FormsModule} from '@angular/forms';
import {TranslatePipe} from '@ngx-translate/core';
import {MatButton} from '@angular/material/button';
import {MatCard, MatCardContent, MatCardHeader} from '@angular/material/card';
import {MatFormField, MatLabel} from '@angular/material/form-field';
import {MatInput} from '@angular/material/input';
import {MtxSelect} from '@ng-matero/extensions/select';
import {MatSlideToggle} from '@angular/material/slide-toggle';
import {MatTooltip} from '@angular/material/tooltip';
import {NgxMaterialTimepickerModule} from 'ngx-material-timepicker';
import {EformNewSubheaderComponent} from 'src/app/common/modules/eform-shared/components';

@Component({
    selector: 'app-time-planning-settings',
    imports: [NgIf, NgFor, FormsModule, TranslatePipe, MatButton, MatCard, MatCardContent, MatCardHeader, MatFormField, MatLabel, MatInput, MtxSelect, MatSlideToggle, MatTooltip, NgxMaterialTimepickerModule, EformNewSubheaderComponent],
    templateUrl: './time-planning-settings.component.html',
    styleUrls: ['./time-planning-settings.component.scss'],
})
export class TimePlanningSettingsComponent implements OnInit, OnDestroy {
  private timePlanningPnSettingsService = inject(TimePlanningPnSettingsService);
  private store = inject(Store);
  private payrollExportService = inject(TimePlanningPnPayrollExportService);
  private dialog = inject(MatDialog);
  private toastrService = inject(ToastrService);

  getSettings$: Subscription;
  settingsModel: TimePlanningSettingsModel = new TimePlanningSettingsModel();
  previousData: TimePlanningSettingsModel = new TimePlanningSettingsModel();
  public selectCurrentUserIsFirstUser$ = this.store.select(selectCurrentUserIsFirstUser);

  payrollSettings: PayrollIntegrationSettingsModel = { payrollSystem: 0, cutoffDay: 19 };
  payrollSystemOptions = [
    { value: 0, label: 'None' },
    { value: 1, label: 'DanLøn' },
    { value: 2, label: 'DataLøn' },
    { value: PAYROLL_SYSTEM_INTECT, label: 'INTECT' }
  ];
  intectEnvironmentOptions = [
    { value: INTECT_TEST_URL, label: 'Test' },
    { value: INTECT_PRODUCTION_URL, label: 'Production' }
  ];
  testingConnection = false;
  /** Snapshot of the payroll settings as last loaded from the server. */
  private savedPayrollSettings = '';

  get isIntect(): boolean {
    return this.payrollSettings.payrollSystem === PAYROLL_SYSTEM_INTECT;
  }

  /** Test connection uses the stored settings, so it is only offered when nothing is unsaved. */
  get payrollSettingsDirty(): boolean {
    return !!this.payrollSettings.apiSecret || this.payrollSnapshot() !== this.savedPayrollSettings;
  }

  private payrollSnapshot(): string {
    const {payrollSystem, cutoffDay, apiBaseUrl, apiKey, externalCompanyId} = this.payrollSettings;
    return JSON.stringify({
      payrollSystem,
      cutoffDay,
      apiBaseUrl: apiBaseUrl ?? null,
      apiKey: apiKey ?? null,
      externalCompanyId: externalCompanyId ?? null,
    });
  }

  

  ngOnInit() {
    this.previousData = {...this.settingsModel};
    this.getSettings();
    this.getPayrollSettings();
  }

  ngOnDestroy() {
  }

  getSettings() {
    this.getSettings$ = this.timePlanningPnSettingsService.getAllSettings().subscribe((data) => {
      if (data && data.success) {
        this.settingsModel = data.model;
      }
    });
  }


  getConvertedValue(minutes: number, compareMinutes?: number): string {
    const hours = Math.floor(minutes / 60);
    const mins = minutes % 60;
    let result = `${this.padZero(hours)}:${this.padZero(mins)}`;
    if (result === '00:00' && (compareMinutes === 0 || compareMinutes === undefined || compareMinutes === null)) {
      result = '';
    }
    return result;
  }

  setMinutes(event: any, field: string): void {
    const [hours, mins] = event.split(':').map(Number);
    this.settingsModel[field] = (hours * 60) + mins;
    // this.calculateHours();
    this.previousData = {...this.settingsModel};
  }

  private padZero(num: number): string {
    return num < 10 ? `0${num}` : `${num}`;
  }

  updateGoogleSheetSettings() {
    if (this.settingsModel.dayOfPayment > 28) {
      this.settingsModel.dayOfPayment = 28;
    }
    this.timePlanningPnSettingsService.updateSettings(this.settingsModel).subscribe((data) => {
      if (data && data.success) {
        this.getSettings();
      }
    });
  }

  resetGlobalAutoBreakCalculationSettings() {
    this.timePlanningPnSettingsService.resetGlobalAutoBreakCalculationSettings().subscribe((data) => {
      if (data && data.success) {
        this.getSettings();
      }
    })
  }

  getPayrollSettings() {
    this.timePlanningPnSettingsService.getPayrollSettings().subscribe((data) => {
      if (data && data.success && data.model) {
        this.payrollSettings = { ...data.model, apiSecret: '' };
        this.savedPayrollSettings = this.payrollSnapshot();
      }
    });
  }

  testIntectConnection() {
    this.testingConnection = true;
    this.payrollExportService.testIntectConnection().subscribe({
      next: (result) => {
        this.testingConnection = false;
        if (result && result.success) {
          this.toastrService.success(result.message);
        } else {
          this.toastrService.error(result?.message);
        }
      },
      error: () => {
        this.testingConnection = false;
      }
    });
  }

  openIntectMatchDialog() {
    this.dialog.open(IntectEmployeeMatchDialogComponent, {
      width: '900px',
      maxWidth: '95vw',
    });
  }

  updatePayrollSettings() {
    if (this.payrollSettings.cutoffDay < 1) {
      this.payrollSettings.cutoffDay = 1;
    }
    if (this.payrollSettings.cutoffDay > 28) {
      this.payrollSettings.cutoffDay = 28;
    }
    this.timePlanningPnSettingsService.updatePayrollSettings(this.payrollSettings).subscribe((data) => {
      if (data && data.success) {
        this.getPayrollSettings();
      }
    });
  }
}
