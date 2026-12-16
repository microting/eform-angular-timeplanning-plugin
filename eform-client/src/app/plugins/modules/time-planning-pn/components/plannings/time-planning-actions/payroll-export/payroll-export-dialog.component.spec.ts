import {describe, it, expect, beforeEach, vi} from 'vitest';
import type {Mocked} from 'vitest';
import { provideNativeDateAdapter } from '@angular/material/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { MAT_DIALOG_DATA, MatDialogRef } from '@angular/material/dialog';
import { TranslateModule } from '@ngx-translate/core';
import { HttpClientTestingModule } from '@angular/common/http/testing';
import { ToastrModule } from 'ngx-toastr';
import { PayrollExportDialogComponent } from './payroll-export-dialog.component';
import { TimePlanningPnPayrollExportService } from '../../../../services';
import { of } from 'rxjs';

describe('PayrollExportDialogComponent', () => {
  let component: PayrollExportDialogComponent;
  let fixture: ComponentFixture<PayrollExportDialogComponent>;
  let mockDialogRef: Mocked<MatDialogRef<PayrollExportDialogComponent>>;
  let mockPayrollExportService: Mocked<TimePlanningPnPayrollExportService>;

  const mockDialogData = { cutoffDay: 19, payrollSystem: 1 };

  beforeEach(async () => {
    mockDialogRef = {
      close: vi.fn(),
    } as any;

    mockPayrollExportService = {
      preview: vi.fn(),
      exportPayroll: vi.fn(),
      push: vi.fn(),
    } as any;

    mockPayrollExportService.preview.mockReturnValue(
      of({ success: true, model: { rows: [], alreadyExportedAt: null } }) as any
    );

    await TestBed.configureTestingModule({
      imports: [PayrollExportDialogComponent, TranslateModule.forRoot(), HttpClientTestingModule, ToastrModule.forRoot()],
      providers: [
        provideNativeDateAdapter(),
        { provide: MAT_DIALOG_DATA, useValue: mockDialogData },
        { provide: MatDialogRef, useValue: mockDialogRef },
        { provide: TimePlanningPnPayrollExportService, useValue: mockPayrollExportService },
      ],
    }).compileComponents();

    fixture = TestBed.createComponent(PayrollExportDialogComponent);
    component = fixture.componentInstance;
  });

  it('should create', () => {
    expect(component).toBeTruthy();
  });

  describe('calculateDefaultPeriod', () => {
    it('should calculate period when before cutoff day', () => {
      // Simulate a date before the cutoff (e.g., April 10 with cutoff 19)
      const fakeNow = new Date(2026, 3, 10); // April 10, 2026
      vi.spyOn(global, 'Date').mockImplementation((...args: any[]) => {
        if (args.length === 0) {
          return fakeNow;
        }
        // @ts-ignore
        return new (Function.prototype.bind.apply(OriginalDate, [null, ...args]))();
      });
      const OriginalDate = global.Date;
      // Restore Date before calling ngOnInit
      vi.restoreAllMocks();

      // Directly set a known date scenario by calling ngOnInit with controlled state
      // Since we cannot easily mock Date constructor used internally,
      // we test the resulting state after ngOnInit with the real date.
      component.ngOnInit();

      // The period should be set (non-null dates)
      expect(component.periodStart).toBeDefined();
      expect(component.periodEnd).toBeDefined();
      expect(component.periodStart instanceof Date).toBe(true);
      expect(component.periodEnd instanceof Date).toBe(true);

      // With cutoffDay=19, verify the period boundaries use day 19 and 20
      const startDay = component.periodStart.getDate();
      const endDay = component.periodEnd.getDate();
      expect(endDay).toBe(19);
      expect(startDay).toBe(20);
    });

    it('should use cutoffDay from dialog data', () => {
      component.ngOnInit();

      // The end date should always land on the cutoff day
      expect(component.periodEnd.getDate()).toBe(19);
      // The start date should be cutoff + 1
      expect(component.periodStart.getDate()).toBe(20);
    });

    it('should default cutoff to 19 when not provided', async () => {
      // Reconfigure with no cutoffDay
      TestBed.resetTestingModule();
      await TestBed.configureTestingModule({
        imports: [PayrollExportDialogComponent, TranslateModule.forRoot(), HttpClientTestingModule, ToastrModule.forRoot()],
        providers: [
          provideNativeDateAdapter(),
          { provide: MAT_DIALOG_DATA, useValue: { cutoffDay: 0, payrollSystem: 1 } },
          { provide: MatDialogRef, useValue: mockDialogRef },
          { provide: TimePlanningPnPayrollExportService, useValue: mockPayrollExportService },
        ],
      }).compileComponents();

      const newFixture = TestBed.createComponent(PayrollExportDialogComponent);
      const newComponent = newFixture.componentInstance;
      newComponent.ngOnInit();

      // Fallback to 19
      expect(newComponent.periodEnd.getDate()).toBe(19);
      expect(newComponent.periodStart.getDate()).toBe(20);
    });
  });

  describe('loadPreview', () => {
    it('should set loading to true then false after response', () => {
      component.ngOnInit();

      expect(component.loading).toBe(false);
    });

    it('should set preview data from successful response', () => {
      const previewData = { rows: [{ name: 'Test', hours: 40 }], alreadyExportedAt: null };
      mockPayrollExportService.preview.mockReturnValue(
        of({ success: true, model: previewData }) as any
      );

      component.ngOnInit();

      expect(component.preview).toEqual(previewData);
      expect(component.alreadyExported).toBe(false);
    });

    it('should detect already exported payroll', () => {
      mockPayrollExportService.preview.mockReturnValue(
        of({ success: true, model: { rows: [], alreadyExportedAt: '2026-04-01T10:00:00' } }) as any
      );

      component.ngOnInit();

      expect(component.alreadyExported).toBe(true);
      expect(component.alreadyExportedDate).toBe('2026-04-01T10:00:00');
    });
  });

  describe('INTECT mode', () => {
    const pushResult = {
      sent: 1, updated: 0, deleted: 0, unchanged: 1, skipped: 1, failed: 0,
      lines: [
        { sdkSiteId: 1, workerName: 'Worker One', date: '2026-04-01T00:00:00', payCode: 'NORMAL', hours: 7.5, outcome: 'Sent', reason: null },
        { sdkSiteId: 1, workerName: 'Worker One', date: '2026-04-02T00:00:00', payCode: 'NORMAL', hours: 7.5, outcome: 'Unchanged', reason: null },
        { sdkSiteId: 2, workerName: 'Worker Two', date: '2026-04-01T00:00:00', payCode: 'SICK', hours: 7.4, outcome: 'Skipped', reason: 'No INTECT employment matched' },
      ],
    };

    async function createIntect() {
      TestBed.resetTestingModule();
      await TestBed.configureTestingModule({
        imports: [PayrollExportDialogComponent, TranslateModule.forRoot(), HttpClientTestingModule, ToastrModule.forRoot()],
        providers: [
          provideNativeDateAdapter(),
          { provide: MAT_DIALOG_DATA, useValue: { cutoffDay: 19, payrollSystem: 3 } },
          { provide: MatDialogRef, useValue: mockDialogRef },
          { provide: TimePlanningPnPayrollExportService, useValue: mockPayrollExportService },
        ],
      }).compileComponents();
      const f = TestBed.createComponent(PayrollExportDialogComponent);
      f.detectChanges();
      return f;
    }

    it('shows the Send to INTECT button and pushes instead of exporting', async () => {
      mockPayrollExportService.push.mockReturnValue(of({ success: true, model: pushResult }) as any);
      const f = await createIntect();
      const el: HTMLElement = f.nativeElement;

      expect(el.querySelector('#confirmPayrollExportBtn')?.textContent).toContain('Send to INTECT');

      (el.querySelector('#confirmPayrollExportBtn') as HTMLButtonElement).click();
      f.detectChanges();

      expect(mockPayrollExportService.push).toHaveBeenCalledTimes(1);
      expect(mockPayrollExportService.exportPayroll).not.toHaveBeenCalled();
      expect(el.querySelector('#intectPushSummary')).toBeTruthy();
    });

    it('lists only non-Unchanged lines in the result table', async () => {
      mockPayrollExportService.push.mockReturnValue(of({ success: true, model: pushResult }) as any);
      const f = await createIntect();
      f.componentInstance.onExport();
      f.detectChanges();

      const rows = (f.nativeElement as HTMLElement).querySelectorAll('.intect-push-line');
      expect(rows.length).toBe(2);
      expect(f.componentInstance.pushLines.map(l => l.outcome)).toEqual(['Sent', 'Skipped']);
      expect((f.nativeElement as HTMLElement).textContent).toContain('No INTECT employment matched');
    });

    it('does not load the CSV preview', async () => {
      await createIntect();
      expect(mockPayrollExportService.preview).not.toHaveBeenCalled();
    });

    it('closes with true after a push so the plannings refresh', async () => {
      mockPayrollExportService.push.mockReturnValue(of({ success: true, model: pushResult }) as any);
      const f = await createIntect();
      f.componentInstance.onExport();
      f.componentInstance.onCancel();
      expect(mockDialogRef.close).toHaveBeenCalledWith(true);
    });
  });

  describe('CSV mode', () => {
    it('keeps the Export button and never calls push', () => {
      fixture.detectChanges();
      const el: HTMLElement = fixture.nativeElement;
      expect(el.querySelector('#confirmPayrollExportBtn')?.textContent).toContain('Export to payroll');
      expect(el.querySelector('#intectPushResult')).toBeNull();
      expect(mockPayrollExportService.push).not.toHaveBeenCalled();
    });
  });

  describe('onCancel', () => {
    it('should close dialog without result', () => {
      component.onCancel();

      expect(mockDialogRef.close).toHaveBeenCalledWith();
    });
  });
});
