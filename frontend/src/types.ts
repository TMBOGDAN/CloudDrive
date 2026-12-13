export interface Entry { id: string; driveId: string; parentId: string | null; kind: 'Folder' | 'File'; name: string; sizeBytes: number | null; mediaType: string | null; revision: number; updatedAt: string; canEdit: boolean; isOwner: boolean }
export interface EntryPage { items: Entry[]; nextCursor: string | null }
export interface Drive { id: string; rootId: string; quotaBytes: number; usedBytes: number; reservedBytes: number }
export interface Profile { id: string; displayName: string; email: string; theme: string }
export interface Upload { id: string; state: string; expectedSize: number; partSize: number; partCount: number; confirmedParts: { partNumber: number; sizeBytes: number; eTag: string }[]; expiresAt: string; entryId: string | null; failureCode: string | null }
export interface Notice { id: string; message: string; createdAt: string; readAt: string | null }
export interface Version { id: string; number: number; sizeBytes: number; createdAt: string; isCurrent: boolean }
