import {describe, it, expect, beforeEach, vi} from 'vitest';
import type {Mocked} from 'vitest';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { AssignedSiteDialogComponent } from './assigned-site-dialog.component';
import { MAT_DIALOG_DATA } from '@angular/material/dialog';
import { FormBuilder, ReactiveFormsModule } from '@angular/forms';
import { TimePlanningPnSettingsService, TimePlanningPnPayRuleSetsService } from '../../../../services';
import { Store } from '@ngrx/store';
import { of } from 'rxjs';
import { TranslateModule } from '@ngx-translate/core';
import { HttpClientTestingModule } from '@angular/common/http/testing';

describe('AssignedSiteDialogComponent', () => {
  let component: AssignedSiteDialogComponent;
  let fixture: ComponentFixture<AssignedSiteDialogComponent>;
  let mockSettingsService: Mocked<TimePlanningPnSettingsService>;
  let mockPayRuleSetsService: Mocked<TimePlanningPnPayRuleSetsService>;
  let mockStore: Mocked<Store>;

  const mockAssignedSiteData = {
    id: 1,
    siteId: 1,
    siteName: 'Test Site',
    useGoogleSheetAsDefault: false,
    useOnlyPlanHours: false,
    autoBreakCalculationActive: false,
    allowPersonalTimeRegistration: true,
    allowEditOfRegistrations: true,
    usePunchClock: false,
    usePunchClockWithAllowRegisteringInHistory: false,
    allowAcceptOfPlannedHours: false,
    daysBackInTimeAllowedEditingEnabled: false,
    thirdShiftActive: false,
    fourthShiftActive: false,
    fifthShiftActive: false,
    resigned: false,
    resignedAtDate: new Date().toISOString(),
    isManager: false,
    managingTagIds: [],
    payRuleSetId: null,
    mondayPlanHours: 0,
    tuesdayPlanHours: 0,
    wednesdayPlanHours: 0,
    thursdayPlanHours: 0,
    fridayPlanHours: 0,
    saturdayPlanHours: 0,
    sundayPlanHours: 0,
    mondayCalculatedHours: null,
    tuesdayCalculatedHours: null,
    wednesdayCalculatedHours: null,
    thursdayCalculatedHours: null,
    fridayCalculatedHours: null,
    saturdayCalculatedHours: null,
    sundayCalculatedHours: null,
    startMonday: 480, // 08:00
    endMonday: 1020, // 17:00
    breakMonday: 60, // 1 hour
  };

  beforeEach(async () => {
    mockSettingsService = {
      getGlobalAutoBreakCalculationSettings: vi.fn(),
      updateAssignedSite: vi.fn(),
      getAssignedSite: vi.fn(),
      getAvailableTags: vi.fn(),
    } as any;
    mockPayRuleSetsService = {
      getPayRuleSets: vi.fn(),
    } as any;
    mockStore = {
      select: vi.fn(),
    } as any;

    mockStore.select.mockReturnValue(of(true));
    mockSettingsService.getGlobalAutoBreakCalculationSettings.mockReturnValue(
      of({ success: true, model: {} }) as any
    );
    mockSettingsService.getAvailableTags.mockReturnValue(
      of({ success: true, model: [] }) as any
    );
    mockPayRuleSetsService.getPayRuleSets.mockReturnValue(
      of({ success: true, model: { payRuleSets: [], total: 0 } }) as any
    );

    await TestBed.configureTestingModule({
      imports: [AssignedSiteDialogComponent, ReactiveFormsModule, TranslateModule.forRoot(), HttpClientTestingModule],
      providers: [
        FormBuilder,
        { provide: MAT_DIALOG_DATA, useValue: mockAssignedSiteData },
        { provide: TimePlanningPnSettingsService, useValue: mockSettingsService },
        { provide: TimePlanningPnPayRuleSetsService, useValue: mockPayRuleSetsService },
        { provide: Store, useValue: mockStore },
      ]
    }).compileComponents();

    fixture = TestBed.createComponent(AssignedSiteDialogComponent);
    component = fixture.componentInstance;
  });

  it('should create', () => {
    expect(component).toBeTruthy();
  });

  describe('Pay rule sets availability', () => {
    it('should fetch pay rule sets for an admin', () => {
      component.ngOnInit();

      expect(mockPayRuleSetsService.getPayRuleSets).toHaveBeenCalledWith({ offset: 0, pageSize: 1000 });
    });

    it('should ALSO fetch pay rule sets for a non-admin (listing is no longer admin-only)', () => {
      // GET api/time-planning-pn/pay-rule-sets used to be [Authorize(Roles =
      // Admin)], so a non-admin's 403 was escalated into a forced logout and
      // the fetch had to be skipped. Listing and reading a rule set are now
      // open to any authenticated user so non-admins can pick one for an
      // assigned site; only creating/editing/deleting stays admin-only.
      mockStore.select.mockReturnValue(of(false));
      // Re-create so the selectCurrentUserIsAdmin$ class field picks up the
      // non-admin stream (it is captured at construction time).
      fixture = TestBed.createComponent(AssignedSiteDialogComponent);
      component = fixture.componentInstance;

      component.ngOnInit();

      expect(mockPayRuleSetsService.getPayRuleSets).toHaveBeenCalledWith({ offset: 0, pageSize: 1000 });
    });

    it('should still initialize payRuleSetId from dialog data for a non-admin', () => {
      mockStore.select.mockReturnValue(of(false));
      fixture = TestBed.createComponent(AssignedSiteDialogComponent);
      component = fixture.componentInstance;

      component.ngOnInit();

      expect(component.assignedSiteForm.get('payRuleSetId')).toBeDefined();
      expect(component.assignedSiteForm.get('payRuleSetId')?.value)
        .toBe((mockAssignedSiteData as any).payRuleSetId ?? null);
    });
  });

  describe('INTECT employment (admin only)', () => {
    // Mirrors the template's *ngIf expressions without detectChanges (see the
    // editing-policy block below for why the template is not rendered here):
    //   field:  !data.resigned && (selectCurrentUserIsAdmin$ | async)
    //   header: !data.resigned && (availablePayRuleSets.length > 0 || (selectCurrentUserIsAdmin$ | async))
    function createAs(isAdmin: boolean): AssignedSiteDialogComponent {
      mockStore.select.mockReturnValue(of(isAdmin));
      const newFixture = TestBed.createComponent(AssignedSiteDialogComponent);
      const c = newFixture.componentInstance;
      c.ngOnInit();
      return c;
    }

    function adminOf(c: AssignedSiteDialogComponent): boolean {
      let isAdmin = false;
      c.selectCurrentUserIsAdmin$.subscribe((v: boolean) => (isAdmin = v));
      return isAdmin;
    }

    const isFieldVisible = (c: AssignedSiteDialogComponent) => !c.data.resigned && adminOf(c);
    const isHeaderVisible = (c: AssignedSiteDialogComponent) =>
      !c.data.resigned && (c.availablePayRuleSets.length > 0 || adminOf(c));

    it('should initialize intectUserEmploymentId from dialog data', () => {
      const c = createAs(true);
      expect(c.assignedSiteForm.get('intectUserEmploymentId')?.value)
        .toBe((mockAssignedSiteData as any).intectUserEmploymentId ?? null);
    });

    it('should show the INTECT field and the payroll header to an admin without pay rule sets', () => {
      const c = createAs(true);
      expect(c.availablePayRuleSets.length).toBe(0);
      expect(isFieldVisible(c)).toBe(true);
      expect(isHeaderVisible(c)).toBe(true);
    });

    it('should hide the INTECT field and the empty payroll header from a non-admin', () => {
      const c = createAs(false);
      expect(isFieldVisible(c)).toBe(false);
      expect(isHeaderVisible(c)).toBe(false);
    });
  });

  describe('Time Conversion Utilities', () => {
    describe('padZero', () => {
      it('should pad single digit numbers with zero', () => {
        expect(component.padZero(0)).toBe('00');
        expect(component.padZero(5)).toBe('05');
        expect(component.padZero(9)).toBe('09');
      });

      it('should not pad double digit numbers', () => {
        expect(component.padZero(10)).toBe('10');
        expect(component.padZero(59)).toBe('59');
        expect(component.padZero(99)).toBe('99');
      });
    });

    describe('getConvertedValue', () => {
      it('should convert minutes to time format HH:MM', () => {
        expect(component.getConvertedValue(0, 0)).toBe('');
        expect(component.getConvertedValue(60)).toBe('01:00');
        expect(component.getConvertedValue(90)).toBe('01:30');
        expect(component.getConvertedValue(480)).toBe('08:00'); // 8 hours
        expect(component.getConvertedValue(1020)).toBe('17:00'); // 17 hours
      });

      it('should return empty string when minutes is 0 and compareMinutes is also 0', () => {
        expect(component.getConvertedValue(0, 0)).toBe('');
      });

      it('should return 00:00 when both minutes and compareMinutes are null or undefined', () => {
        expect(component.getConvertedValue(0, null)).toBe('');
        expect(component.getConvertedValue(0, undefined)).toBe('');
      });

      it('should handle minutes with remainders correctly', () => {
        expect(component.getConvertedValue(125)).toBe('02:05'); // 2 hours 5 minutes
        expect(component.getConvertedValue(517)).toBe('08:37'); // 8 hours 37 minutes
      });
    });
  });

  describe('Shift Hours Calculation', () => {
    describe('calculateDayHours', () => {
      it('should calculate hours for a single shift without break', () => {
        // 8:00 to 17:00 = 9 hours
        const result = component.calculateDayHours(480, 1020, 0, 0, 0, 0);
        expect(result).toBe('9:0');
      });

      it('should calculate hours for a single shift with break', () => {
        // 8:00 to 17:00 with 1 hour break = 8 hours
        const result = component.calculateDayHours(480, 1020, 60, 0, 0, 0);
        expect(result).toBe('8:0');
      });

      it('should calculate hours for two shifts', () => {
        // First shift: 8:00 to 12:00 (4 hours)
        // Second shift: 13:00 to 17:00 (4 hours)
        // Total: 8 hours
        const result = component.calculateDayHours(480, 720, 0, 780, 1020, 0);
        expect(result).toBe('8:0');
      });

      it('should handle breaks in both shifts', () => {
        // First shift: 8:00 to 12:00 - 30 min break = 3.5 hours
        // Second shift: 13:00 to 17:00 - 30 min break = 3.5 hours
        // Total: 7 hours
        const result = component.calculateDayHours(480, 720, 30, 780, 1020, 30);
        expect(result).toBe('7:0');
      });

      it('should handle shifts with partial hours', () => {
        // 8:00 to 16:30 with 30 min break = 8 hours
        const result = component.calculateDayHours(480, 990, 30, 0, 0, 0);
        expect(result).toBe('8:0');
      });

      it('should return 0:0 when no shifts are provided', () => {
        const result = component.calculateDayHours(0, 0, 0, 0, 0, 0);
        expect(result).toBe('0:0');
      });

      it('should handle only second shift', () => {
        // Second shift only: 13:00 to 17:00 = 4 hours
        const result = component.calculateDayHours(0, 0, 0, 780, 1020, 0);
        expect(result).toBe('4:0');
      });
    });
  });

  describe('Form Initialization', () => {
    it('should initialize form with correct structure', () => {
      component.ngOnInit();

      expect(component.assignedSiteForm).toBeDefined();
      expect(component.assignedSiteForm.get('useGoogleSheetAsDefault')).toBeDefined();
      expect(component.assignedSiteForm.get('useOnlyPlanHours')).toBeDefined();
      expect(component.assignedSiteForm.get('planHours')).toBeDefined();
      expect(component.assignedSiteForm.get('firstShift')).toBeDefined();
      expect(component.assignedSiteForm.get('secondShift')).toBeDefined();
      expect(component.assignedSiteForm.get('isManager')).toBeDefined();
      expect(component.assignedSiteForm.get('managingTagIds')).toBeDefined();
    });

    it('should populate form with data values', () => {
      component.ngOnInit();

      expect(component.assignedSiteForm.get('useGoogleSheetAsDefault')?.value).toBe(false);
      expect(component.assignedSiteForm.get('useOnlyPlanHours')?.value).toBe(false);
      expect(component.assignedSiteForm.get('isManager')?.value).toBe(false);
      expect(component.assignedSiteForm.get('managingTagIds')?.value).toEqual([]);
    });

    it('should call getAvailableTags on initialization', () => {
      component.ngOnInit();

      expect(mockSettingsService.getAvailableTags).toHaveBeenCalled();
    });

    it('should load available tags from service', () => {
      const mockTags = [
        { id: 1, name: 'Tag 1' },
        { id: 2, name: 'Tag 2' }
      ];
      mockSettingsService.getAvailableTags.mockReturnValue(
        of({ success: true, model: mockTags }) as any
      );

      component.ngOnInit();

      expect(component.availableTags).toEqual(mockTags);
    });

    it('should handle tags loading error gracefully', () => {
      const consoleErrorSpy = vi.spyOn(console, 'error').mockImplementation(() => undefined);
      mockSettingsService.getAvailableTags.mockReturnValue(
        of({ success: false, model: null }) as any
      );

      component.ngOnInit();

      expect(component.availableTags).toEqual([]);
      consoleErrorSpy.mockRestore();
    });

    it('should create shift forms for each day of the week', () => {
      component.ngOnInit();

      const days = ['monday', 'tuesday', 'wednesday', 'thursday', 'friday', 'saturday', 'sunday'];
      const firstShift = component.assignedSiteForm.get('firstShift');

      days.forEach(day => {
        expect(firstShift?.get(day)).toBeDefined();
        expect(firstShift?.get(day)?.get('start')).toBeDefined();
        expect(firstShift?.get(day)?.get('end')).toBeDefined();
        expect(firstShift?.get(day)?.get('break')).toBeDefined();
      });
    });
  });

  describe('Break Settings', () => {
    beforeEach(() => {
      component.ngOnInit();
      mockSettingsService.getGlobalAutoBreakCalculationSettings.mockReturnValue(
        of({
          success: true,
          model: {
            mondayBreakMinutesDivider: 480,
            mondayBreakMinutesPrDivider: 30,
            mondayBreakMinutesUpperLimit: 60
          }
        }) as any
      );
    });

    it('should copy break settings from global settings for monday', () => {
      // Reinitialize to get the new global settings
      component.ngOnInit();

      component.copyBreakSettings('monday');

      const mondayBreak = component.assignedSiteForm.get('autoBreakSettings')?.get('monday');
      expect(mondayBreak?.get('breakMinutesDivider')?.value).toBe('08:00');
      expect(mondayBreak?.get('breakMinutesPrDivider')?.value).toBe('00:30');
      expect(mondayBreak?.get('breakMinutesUpperLimit')?.value).toBe('01:00');
    });

    it('should handle missing global settings gracefully', () => {
      component['globalAutoBreakSettings'] = null;

      component.copyBreakSettings('monday');

      // Should not throw error and should not modify values
      const mondayBreak = component.assignedSiteForm.get('autoBreakSettings')?.get('monday');
      expect(mondayBreak).toBeDefined();
    });
  });

  describe('Data Change Detection', () => {
    it('should detect when data has changed', () => {
      component.ngOnInit();

      expect(component.hasDataChanged()).toBe(false);

      component.data.useGoogleSheetAsDefault = true;

      expect(component.hasDataChanged()).toBe(true);
    });
  });

  describe('Time Field Update', () => {
    it('should set minutes correctly from time string', () => {
      component.ngOnInit();

      component.setMinutes('08:30', 'startMonday');

      expect(component.data['startMonday']).toBe(510); // 8*60 + 30
    });

    it('should set minutes to 0 when empty value provided', () => {
      component.ngOnInit();
      component.data['startMonday'] = 480;

      component.setMinutes('', 'startMonday');

      expect(component.data['startMonday']).toBe(0);
    });

    it('should handle different time formats', () => {
      component.ngOnInit();

      component.setMinutes('12:00', 'startMonday');
      expect(component.data['startMonday']).toBe(720); // 12*60

      component.setMinutes('00:30', 'endMonday');
      expect(component.data['endMonday']).toBe(30);
    });
  });

  describe('FormGroup Getters', () => {
    beforeEach(() => {
      component.ngOnInit();
    });

    it('should return plan hours form group', () => {
      const planHoursGroup = component.getPlanHoursFormGroup();
      expect(planHoursGroup).toBeDefined();
      expect(planHoursGroup.get('monday')).toBeDefined();
    });

    it('should return auto break settings form group', () => {
      const autoBreakGroup = component.getAutoBreakSettingsFormGroup();
      expect(autoBreakGroup).toBeDefined();
      expect(autoBreakGroup.get('monday')).toBeDefined();
    });

    it('should return first shift form group', () => {
      const firstShiftGroup = component.getFirstShiftFormGroup();
      expect(firstShiftGroup).toBeDefined();
      expect(firstShiftGroup.get('monday')).toBeDefined();
    });

    it('should return second shift form group', () => {
      const secondShiftGroup = component.getSecondShiftFormGroup();
      expect(secondShiftGroup).toBeDefined();
    });

    it('should return third shift form group', () => {
      const thirdShiftGroup = component.getThirdShiftFormGroup();
      expect(thirdShiftGroup).toBeDefined();
    });

    it('should return fourth shift form group', () => {
      const fourthShiftGroup = component.getFourthShiftFormGroup();
      expect(fourthShiftGroup).toBeDefined();
    });

    it('should return fifth shift form group', () => {
      const fifthShiftGroup = component.getFifthShiftFormGroup();
      expect(fifthShiftGroup).toBeDefined();
    });
  });

  describe('Manager and Tags Functionality', () => {
    beforeEach(() => {
      // Call ngOnInit to initialize the form without rendering the template
      component.ngOnInit();
    });

    it('should initialize isManager form control with false by default', () => {
      const isManagerControl = component.assignedSiteForm.get('isManager');
      expect(isManagerControl).toBeDefined();
      expect(isManagerControl?.value).toBe(false);
    });

    it('should initialize managingTagIds form control with empty array by default', () => {
      const managingTagIdsControl = component.assignedSiteForm.get('managingTagIds');
      expect(managingTagIdsControl).toBeDefined();
      expect(managingTagIdsControl?.value).toEqual([]);
    });

    it('should set isManager to true when toggled', () => {
      const isManagerControl = component.assignedSiteForm.get('isManager');
      isManagerControl?.setValue(true);
      expect(isManagerControl?.value).toBe(true);
    });

    it('should update managingTagIds when tags are selected', () => {
      const managingTagIdsControl = component.assignedSiteForm.get('managingTagIds');
      const selectedTags = [1, 2, 3];
      managingTagIdsControl?.setValue(selectedTags);
      expect(managingTagIdsControl?.value).toEqual(selectedTags);
    });

    it('should initialize availableTags as empty array', () => {
      expect(component.availableTags).toBeDefined();
      expect(component.availableTags).toEqual([]);
    });

    it('should preserve isManager value from data', () => {
      const dataWithManager = {
        ...mockAssignedSiteData,
        isManager: true,
        managingTagIds: [1, 2]
      };

      TestBed.resetTestingModule();
      TestBed.configureTestingModule({
        imports: [AssignedSiteDialogComponent, ReactiveFormsModule, TranslateModule.forRoot(), HttpClientTestingModule],
        providers: [
          FormBuilder,
          { provide: MAT_DIALOG_DATA, useValue: dataWithManager },
          { provide: TimePlanningPnSettingsService, useValue: mockSettingsService },
          { provide: TimePlanningPnPayRuleSetsService, useValue: mockPayRuleSetsService },
          { provide: Store, useValue: mockStore },
        ]
      }).compileComponents();

      const newFixture = TestBed.createComponent(AssignedSiteDialogComponent);
      const newComponent = newFixture.componentInstance;
      // Call ngOnInit to initialize the form without rendering the template
      newComponent.ngOnInit();

      const isManagerControl = newComponent.assignedSiteForm.get('isManager');
      const managingTagIdsControl = newComponent.assignedSiteForm.get('managingTagIds');

      expect(isManagerControl?.value).toBe(true);
      expect(managingTagIdsControl?.value).toEqual([1, 2]);
    });
  });

  describe('Editing-policy section visibility (Axis 2)', () => {
    // The editing-policy section's *ngIf is:
    //   !data.resigned && data.allowPersonalTimeRegistration && (selectCurrentUserIsAdmin$ | async)
    // After the fix, this condition is INDEPENDENT of `entryMethod`. These tests
    // assert (a) the boolean condition evaluates true regardless of entry method
    // and (b) onEntryMethodChange does not mutate editing-policy state.
    //
    // Sibling tests in this file deliberately avoid `fixture.detectChanges()`
    // because, when the bed declared the dialog under NO_ERRORS_SCHEMA, its
    // Material form-control value accessors were not registered. We follow the
    // same pattern here: assert against component state, not the rendered DOM.

    function setupComponentWithData(
      overrides: Partial<typeof mockAssignedSiteData>,
    ): AssignedSiteDialogComponent {
      const data = { ...mockAssignedSiteData, ...overrides };
      TestBed.resetTestingModule();
      TestBed.configureTestingModule({
        imports: [AssignedSiteDialogComponent, ReactiveFormsModule, TranslateModule.forRoot(), HttpClientTestingModule],
        providers: [
          FormBuilder,
          { provide: MAT_DIALOG_DATA, useValue: data },
          { provide: TimePlanningPnSettingsService, useValue: mockSettingsService },
          { provide: TimePlanningPnPayRuleSetsService, useValue: mockPayRuleSetsService },
          { provide: Store, useValue: mockStore },
        ],
      }).compileComponents();
      const newFixture = TestBed.createComponent(AssignedSiteDialogComponent);
      const c = newFixture.componentInstance;
      c.ngOnInit();
      return c;
    }

    /**
     * Reads the same boolean expression the template's *ngIf uses for the
     * editing-policy section (post-fix) — without going through detectChanges,
     * which would require value-accessor mocks for every Material form control
     * in the dialog. mockStore.select returns of(true), so admin is true.
     */
    function isEditingPolicyVisible(c: AssignedSiteDialogComponent): boolean {
      let isAdmin = false;
      c['selectCurrentUserIsAdmin$']?.subscribe((v: boolean) => (isAdmin = v));
      return !c.data.resigned && c.data.allowPersonalTimeRegistration && isAdmin;
    }

    it('should show editing-policy section when entry method is acceptPlanned', () => {
      // Setup: acceptPlanned mode (allowAcceptOfPlannedHours = true,
      // usePunchClock = false), personal time registration enabled,
      // worker not resigned, current user is admin (mockStore returns of(true)).
      const c = setupComponentWithData({
        allowAcceptOfPlannedHours: true,
        usePunchClock: false,
        allowPersonalTimeRegistration: true,
        resigned: false,
      });

      // Sanity: the entry method getter resolves to acceptPlanned.
      expect(c.entryMethod).toBe('acceptPlanned');

      // After the fix, the editing-policy section's *ngIf does NOT include
      // entryMethod, so it must be visible here.
      expect(isEditingPolicyVisible(c)).toBe(true);
    });

    it('should preserve editing-policy values when switching entry method to acceptPlanned', () => {
      // Setup: editingPolicy = 'untilPayroll' (allowEdit=true, daysBack=false),
      // starting in manual mode.
      const c = setupComponentWithData({
        allowEditOfRegistrations: true,
        daysBackInTimeAllowedEditingEnabled: false,
        usePunchClock: false,
        allowAcceptOfPlannedHours: false,
        allowPersonalTimeRegistration: true,
      });

      // Switching the entry method should NOT clobber editing-policy state.
      c.onEntryMethodChange('acceptPlanned');

      expect(c.assignedSiteForm.get('allowEditOfRegistrations')?.value).toBe(true);
      expect(c.data.allowEditOfRegistrations).toBe(true);
      expect(c.data.daysBackInTimeAllowedEditingEnabled).toBe(false);
      // And the entry method itself flipped through correctly.
      expect(c.data.allowAcceptOfPlannedHours).toBe(true);
      expect(c.data.usePunchClock).toBe(false);
    });

    it('should keep editing-policy section visible across all three entry methods', () => {
      const cases: Array<{
        method: 'manual' | 'punchClock' | 'acceptPlanned';
        usePunchClock: boolean;
        allowAcceptOfPlannedHours: boolean;
      }> = [
        { method: 'manual', usePunchClock: false, allowAcceptOfPlannedHours: false },
        { method: 'punchClock', usePunchClock: true, allowAcceptOfPlannedHours: false },
        { method: 'acceptPlanned', usePunchClock: false, allowAcceptOfPlannedHours: true },
      ];

      for (const tc of cases) {
        const c = setupComponentWithData({
          allowPersonalTimeRegistration: true,
          resigned: false,
          usePunchClock: tc.usePunchClock,
          allowAcceptOfPlannedHours: tc.allowAcceptOfPlannedHours,
        });
        expect(c.entryMethod).toBe(tc.method);
        expect(isEditingPolicyVisible(c)).toBe(true);
      }
    });
  });

  describe('1-minute intervals (no longer editable)', () => {
    // We follow the same no-`detectChanges` pattern adopted in PR #1538:
    // assert against component state and observables, not the rendered DOM.
    // Rendering the dialog when the bed declared it under NO_ERRORS_SCHEMA hit
    // NG01203 "No value accessor for form control name: 'resigned'", because
    // Material form-control directives weren't registered in the tested module.

    function setupWithData(
      overrides: Partial<typeof mockAssignedSiteData>,
    ): AssignedSiteDialogComponent {
      const data = { ...mockAssignedSiteData, ...overrides };
      TestBed.resetTestingModule();
      TestBed.configureTestingModule({
        imports: [AssignedSiteDialogComponent, ReactiveFormsModule, TranslateModule.forRoot(), HttpClientTestingModule],
        providers: [
          FormBuilder,
          { provide: MAT_DIALOG_DATA, useValue: data },
          { provide: TimePlanningPnSettingsService, useValue: mockSettingsService },
          { provide: TimePlanningPnPayRuleSetsService, useValue: mockPayRuleSetsService },
          { provide: Store, useValue: mockStore },
        ],
      }).compileComponents();
      const newFixture = TestBed.createComponent(AssignedSiteDialogComponent);
      const c = newFixture.componentInstance;
      c.ngOnInit();
      return c;
    }

    it('should not offer a useOneMinuteIntervals form control', () => {
      // Every site runs on 1-minute intervals (#1740): the checkbox is gone and
      // the server ignores the flag on save, so the form must not carry it.
      const c = setupWithData({ useOneMinuteIntervals: false } as any);
      expect(c.assignedSiteForm.get('useOneMinuteIntervals')).toBeNull();
    });
  });

  describe('Shifts across midnight (overMidnight) sub-option', () => {
    // The checkbox's *ngIf is `data.usePunchClock` inside the mobile-axis block
    // (gated by !data.resigned && data.allowPersonalTimeRegistration && admin).
    // Same no-`detectChanges` pattern as the sibling blocks above: assert
    // against component state, not the rendered DOM (see the first block).

    function setupWithData(
      overrides: Partial<typeof mockAssignedSiteData> & { overMidnight?: boolean },
    ): AssignedSiteDialogComponent {
      const data = { ...mockAssignedSiteData, ...overrides };
      TestBed.resetTestingModule();
      TestBed.configureTestingModule({
        imports: [AssignedSiteDialogComponent, ReactiveFormsModule, TranslateModule.forRoot(), HttpClientTestingModule],
        providers: [
          FormBuilder,
          { provide: MAT_DIALOG_DATA, useValue: data },
          { provide: TimePlanningPnSettingsService, useValue: mockSettingsService },
          { provide: TimePlanningPnPayRuleSetsService, useValue: mockPayRuleSetsService },
          { provide: Store, useValue: mockStore },
        ],
      }).compileComponents();
      const newFixture = TestBed.createComponent(AssignedSiteDialogComponent);
      const c = newFixture.componentInstance;
      c.ngOnInit();
      return c;
    }

    /**
     * Mirrors the checkbox's *ngIf: it renders only inside the mobile-axis
     * block and only while the punch-clock entry method is selected.
     */
    function isOverMidnightVisible(c: AssignedSiteDialogComponent): boolean {
      let isAdmin = false;
      c['selectCurrentUserIsAdmin$']?.subscribe((v: boolean) => (isAdmin = v));
      return !c.data.resigned
        && c.data.allowPersonalTimeRegistration
        && isAdmin
        && c.data.usePunchClock;
    }

    it('should show the checkbox when entry method is punchClock', () => {
      const c = setupWithData({
        usePunchClock: true,
        allowAcceptOfPlannedHours: false,
        allowPersonalTimeRegistration: true,
        resigned: false,
      });

      expect(c.entryMethod).toBe('punchClock');
      expect(isOverMidnightVisible(c)).toBe(true);
    });

    it('should hide the checkbox when entry method is manual', () => {
      const c = setupWithData({
        usePunchClock: false,
        allowAcceptOfPlannedHours: false,
        allowPersonalTimeRegistration: true,
        resigned: false,
      });

      expect(c.entryMethod).toBe('manual');
      expect(isOverMidnightVisible(c)).toBe(false);
    });

    it('should hide the checkbox when entry method is acceptPlanned', () => {
      const c = setupWithData({
        usePunchClock: false,
        allowAcceptOfPlannedHours: true,
        allowPersonalTimeRegistration: true,
        resigned: false,
      });

      expect(c.entryMethod).toBe('acceptPlanned');
      expect(isOverMidnightVisible(c)).toBe(false);
    });

    it('should initialize the overMidnight form control from the model value', () => {
      const cFalse = setupWithData({ usePunchClock: true, overMidnight: false });
      expect(cFalse.assignedSiteForm.get('overMidnight')?.value).toBe(false);

      const cTrue = setupWithData({ usePunchClock: true, overMidnight: true });
      expect(cTrue.assignedSiteForm.get('overMidnight')?.value).toBe(true);
    });

    it('should update the model when the checkbox is toggled', () => {
      const c = setupWithData({ usePunchClock: true, overMidnight: false });

      c.assignedSiteForm.get('overMidnight')?.setValue(true);
      // valueChanges Object.assigns the form value onto `data`, which is what
      // the save button hands back to the caller for updateAssignedSite.
      expect(c.data.overMidnight).toBe(true);

      c.assignedSiteForm.get('overMidnight')?.setValue(false);
      expect(c.data.overMidnight).toBe(false);
    });
  });
});
