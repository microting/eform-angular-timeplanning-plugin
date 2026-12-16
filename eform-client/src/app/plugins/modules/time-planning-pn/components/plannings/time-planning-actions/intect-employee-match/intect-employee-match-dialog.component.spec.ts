import {describe, it, expect, beforeEach, vi} from 'vitest';
import type {Mocked} from 'vitest';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { MatDialogRef } from '@angular/material/dialog';
import { TranslateModule } from '@ngx-translate/core';
import { HttpClientTestingModule } from '@angular/common/http/testing';
import { ToastrModule } from 'ngx-toastr';
import { of } from 'rxjs';
import { IntectEmployeeMatchDialogComponent } from './intect-employee-match-dialog.component';
import { TimePlanningPnPayrollExportService } from '../../../../services';

describe('IntectEmployeeMatchDialogComponent', () => {
  let component: IntectEmployeeMatchDialogComponent;
  let fixture: ComponentFixture<IntectEmployeeMatchDialogComponent>;
  let mockDialogRef: Mocked<MatDialogRef<IntectEmployeeMatchDialogComponent>>;
  let mockService: Mocked<TimePlanningPnPayrollExportService>;

  const options = [
    { userEmploymentId: 11, fullName: 'Anna Example' },
    { userEmploymentId: 12, fullName: 'Bo Example' },
    { userEmploymentId: 13, fullName: 'Bo Example' },
  ];
  const matches = [
    // unique suggestion
    { sdkSiteId: 1, workerName: 'Anna Example', currentUserEmploymentId: null, suggestedUserEmploymentId: 11, ambiguous: false, options },
    // ambiguous: two INTECT employments share the name
    { sdkSiteId: 2, workerName: 'Bo Example', currentUserEmploymentId: null, suggestedUserEmploymentId: null, ambiguous: true, options },
    // already matched
    { sdkSiteId: 3, workerName: 'Cy Example', currentUserEmploymentId: 12, suggestedUserEmploymentId: null, ambiguous: false, options },
  ];

  beforeEach(async () => {
    mockDialogRef = { close: vi.fn() } as any;
    mockService = {
      getIntectEmployeeMatches: vi.fn(),
      updateIntectEmployeeMatches: vi.fn(),
    } as any;
    mockService.getIntectEmployeeMatches.mockReturnValue(of({ success: true, model: matches }) as any);
    mockService.updateIntectEmployeeMatches.mockReturnValue(of({ success: true }) as any);

    await TestBed.configureTestingModule({
      imports: [IntectEmployeeMatchDialogComponent, TranslateModule.forRoot(), HttpClientTestingModule, ToastrModule.forRoot()],
      providers: [
        { provide: MatDialogRef, useValue: mockDialogRef },
        { provide: TimePlanningPnPayrollExportService, useValue: mockService },
      ],
    }).compileComponents();

    fixture = TestBed.createComponent(IntectEmployeeMatchDialogComponent);
    component = fixture.componentInstance;
    component.ngOnInit();
  });

  it('should create and load the matches', () => {
    expect(component).toBeTruthy();
    expect(component.rows.length).toBe(3);
  });

  it('does not confirm anything up front', () => {
    expect(component.rows.every(r => !r.confirmed)).toBe(true);
    expect(component.changedRows.length).toBe(0);
  });

  it('preselects a unique suggestion but not an ambiguous row', () => {
    expect(component.rows[0].selected).toBe(11);
    expect(component.rows[1].selected).toBeNull();
    expect(component.rows[1].match.ambiguous).toBe(true);
    expect(component.rows[2].selected).toBe(12);
  });

  it('save sends only confirmed rows that differ from the stored value', () => {
    component.rows[0].confirmed = true; // confirm the suggestion
    // ambiguous row left alone, matched row left alone
    component.onSave();

    expect(mockService.updateIntectEmployeeMatches).toHaveBeenCalledWith([
      { sdkSiteId: 1, userEmploymentId: 11 },
    ]);
    expect(mockDialogRef.close).toHaveBeenCalledWith(true);
  });

  it('picking an option for an ambiguous row confirms it and it is sent', () => {
    component.rows[1].selected = 13;
    component.onSelectionChange(component.rows[1]);
    component.onSave();

    expect(mockService.updateIntectEmployeeMatches).toHaveBeenCalledWith([
      { sdkSiteId: 2, userEmploymentId: 13 },
    ]);
  });

  it('clearing an existing match sends null for that site only', () => {
    component.rows[2].selected = null;
    component.onSelectionChange(component.rows[2]);
    component.onSave();

    expect(mockService.updateIntectEmployeeMatches).toHaveBeenCalledWith([
      { sdkSiteId: 3, userEmploymentId: null },
    ]);
  });

  it('save with nothing confirmed does not call the API', () => {
    component.onSave();

    expect(mockService.updateIntectEmployeeMatches).not.toHaveBeenCalled();
    expect(mockDialogRef.close).toHaveBeenCalledWith();
  });

  it('cancel closes without a result', () => {
    component.onCancel();
    expect(mockDialogRef.close).toHaveBeenCalledWith();
  });
});
