import assert from 'node:assert/strict'
import test from 'node:test'
import { isCashierOnlyUser } from './cashierRole.ts'

test('isCashierOnlyUser detects Cashier roles and excludes superusers and managers', () => {
  assert.equal(isCashierOnlyUser(null, null), false)
  assert.equal(
    isCashierOnlyUser(
      { email: 'c@test', displayName: 'Касир', roleId: '1', roleName: 'Продавець / Касир' },
      { isSuperuser: false, permissionKeys: [], version: '1' },
    ),
    true,
  )
  assert.equal(
    isCashierOnlyUser(
      { email: 'c@test', displayName: 'Касир', roleId: '1', roleName: 'Касир' },
      { isSuperuser: false, permissionKeys: [], version: '1' },
    ),
    true,
  )
  assert.equal(
    isCashierOnlyUser(
      { email: 'a@test', displayName: 'Адмін', roleId: '1', roleName: 'Продавець / Касир' },
      { isSuperuser: true, permissionKeys: [], version: '1' },
    ),
    false,
  )
  assert.equal(
    isCashierOnlyUser(
      { email: 'm@test', displayName: 'Менеджер', roleId: '2', roleName: 'Менеджер' },
      { isSuperuser: false, permissionKeys: [], version: '1' },
    ),
    false,
  )
  assert.equal(
    isCashierOnlyUser(
      { email: 'w@test', displayName: 'Комірник', roleId: '3', roleName: 'Комірник / Контент' },
      { isSuperuser: false, permissionKeys: [], version: '1' },
    ),
    false,
  )
})
