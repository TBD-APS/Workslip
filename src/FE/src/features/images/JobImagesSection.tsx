import { useEffect, useRef, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  Camera,
  ChevronDown,
  ChevronLeft,
  ChevronRight,
  ChevronUp,
  ImagePlus,
  Loader2,
  Trash2,
  X,
} from 'lucide-react';
import { ConfirmDeleteDialog } from '../../components/common/ConfirmDeleteDialog';
import { useModalAccessibility } from '../../components/common/useModalAccessibility';
import { notify } from '../../lib/toast';
import { getUploadErrorMessage } from '../../lib/uploadError';
import {
  deleteJobImage,
  fetchJobImageBlob,
  fetchJobImageThumbnail,
  listJobImages,
  uploadJobImage,
  type ImageInfo,
} from './imageApi';
import { IMAGE_UPLOAD_ACCEPT, MAX_IMAGE_UPLOAD_MB, validateImageUpload } from './imageUploadPolicy';
import { jobImageBlobQueryKey, jobImageThumbnailQueryKey, jobImagesQueryKey } from './imageQueryKeys';
import { useObjectUrl } from './useObjectUrl';
import './images.css';

const COLLAPSED_IMAGE_COUNT = 4;

type JobImagesSectionProps = {
  jobId: string;
  allowManage?: boolean;
};

export function JobImagesSection(props: JobImagesSectionProps) {
  return <JobImagesSectionContent key={props.jobId} {...props} />;
}

function JobImagesSectionContent({ jobId, allowManage = false }: JobImagesSectionProps) {
  const queryClient = useQueryClient();
  const cameraInputRef = useRef<HTMLInputElement>(null);
  const libraryInputRef = useRef<HTMLInputElement>(null);
  const [uploadProgress, setUploadProgress] = useState<{ current: number; total: number } | null>(null);
  const [imageToDelete, setImageToDelete] = useState<string | null>(null);
  const [previewIndex, setPreviewIndex] = useState<number | null>(null);
  const [expanded, setExpanded] = useState(false);

  const imagesQuery = useQuery({
    queryKey: jobImagesQueryKey(jobId),
    queryFn: () => listJobImages(jobId),
    staleTime: 30_000,
  });

  const deleteMutation = useMutation({
    mutationFn: (imageId: string) => deleteJobImage(jobId, imageId),
    onSuccess: async (_, imageId) => {
      queryClient.removeQueries({ queryKey: jobImageBlobQueryKey(jobId, imageId) });
      await queryClient.invalidateQueries({ queryKey: jobImagesQueryKey(jobId) });
      notify.success('Billedet er slettet');
    },
    onError: () => notify.error('Kunne ikke slette billedet. Prøv igen.'),
  });

  const handleFiles = async (fileList: FileList | null) => {
    const files = Array.from(fileList ?? []);
    if (cameraInputRef.current) cameraInputRef.current.value = '';
    if (libraryInputRef.current) libraryInputRef.current.value = '';
    if (files.length === 0) return;

    const validationResults = files.map((file) => ({ file, error: validateImageUpload(file) }));
    const rejected = validationResults
      .filter((item): item is { file: File; error: string } => Boolean(item.error));
    const validFiles = validationResults
      .filter((item) => item.error === null)
      .map((item) => item.file);

    if (rejected.length > 0) {
      const reasons = [...new Set(rejected.map((item) => item.error))].join(' ');
      notify.error(rejected.length === 1
        ? reasons
        : `${rejected.length} billeder blev afvist. ${reasons}`);
    }
    if (validFiles.length === 0) return;

    let uploadedCount = 0;
    const uploadErrors: string[] = [];
    setUploadProgress({ current: 0, total: validFiles.length });

    for (let index = 0; index < validFiles.length; index += 1) {
      setUploadProgress({ current: index + 1, total: validFiles.length });
      try {
        await uploadJobImage(jobId, validFiles[index]);
        uploadedCount += 1;
      } catch (error) {
        const message = getUploadErrorMessage(error, {
          fallback: `Kunne ikke uploade billede ${index + 1} af ${validFiles.length}. Prøv igen.`,
          tooLarge: `Billedet må højst være ${MAX_IMAGE_UPLOAD_MB} MB.`,
        });
        if (!uploadErrors.includes(message)) uploadErrors.push(message);
      }
    }

    setUploadProgress(null);

    if (uploadErrors.length > 0) {
      const prefix = validFiles.length > 1 ? 'Nogle billeder kunne ikke uploades. ' : '';
      notify.error(`${prefix}${uploadErrors.join(' ')}`);
    }

    if (uploadedCount > 0) {
      await queryClient.invalidateQueries({ queryKey: jobImagesQueryKey(jobId) });
      notify.success(`${uploadedCount} billede${uploadedCount === 1 ? '' : 'r'} uploadet`);
    }
  };

  const confirmDelete = async () => {
    if (!imageToDelete) return;
    const imageId = imageToDelete;
    setImageToDelete(null);
    await deleteMutation.mutateAsync(imageId).catch(() => undefined);
  };

  const images = imagesQuery.data ?? [];
  const hasCollapsedImages = images.length > COLLAPSED_IMAGE_COUNT;
  const visibleImages = expanded ? images : images.slice(0, COLLAPSED_IMAGE_COUNT);
  const hiddenImageCount = Math.max(images.length - COLLAPSED_IMAGE_COUNT, 0);
  const sectionId = `job-images-section-${jobId}`;
  const gridId = `job-images-grid-${jobId}`;
  const toggleId = `job-images-toggle-${jobId}`;

  return (
    <section id={sectionId} className="job-images-section" aria-labelledby={`job-images-${jobId}`}>
      <div className="job-images-heading">
        <div>
          <h3 id={`job-images-${jobId}`}>Billeder</h3>
          <p className="job-images-subtitle">Dokumentation fra sagen</p>
        </div>
        {allowManage && (
          <div className="job-images-upload-actions">
            <input
              id={`job-images-camera-input-${jobId}`}
              ref={cameraInputRef}
              className="sr-only"
              type="file"
              accept={IMAGE_UPLOAD_ACCEPT}
              capture="environment"
              onChange={(event) => void handleFiles(event.target.files)}
              disabled={Boolean(uploadProgress)}
            />
            <input
              id={`job-images-library-input-${jobId}`}
              ref={libraryInputRef}
              className="sr-only"
              type="file"
              accept={IMAGE_UPLOAD_ACCEPT}
              multiple
              onChange={(event) => void handleFiles(event.target.files)}
              disabled={Boolean(uploadProgress)}
            />
            <button
              id={`job-images-camera-button-${jobId}`}
              className="btn btn-secondary job-images-upload job-images-camera-action"
              type="button"
              onClick={() => cameraInputRef.current?.click()}
              disabled={Boolean(uploadProgress)}
            >
              <Camera size={16} aria-hidden="true" />
              Tag billede
            </button>
            <button
              id={`job-images-library-button-${jobId}`}
              className="btn btn-secondary job-images-upload"
              type="button"
              onClick={() => libraryInputRef.current?.click()}
              disabled={Boolean(uploadProgress)}
            >
              {uploadProgress ? <Loader2 size={16} className="spin" aria-hidden="true" /> : <ImagePlus size={16} aria-hidden="true" />}
              {uploadProgress
                ? `Uploader ${uploadProgress.current}/${uploadProgress.total}`
                : 'Vælg billeder'}
            </button>
          </div>
        )}
      </div>

      {imagesQuery.isLoading && (
        <div className="job-images-state" role="status">
          <Loader2 size={18} className="spin" aria-hidden="true" /> Henter billeder...
        </div>
      )}

      {imagesQuery.isError && (
        <div className="job-images-state job-images-state--error">
          Kunne ikke hente billederne.
          <button className="btn-link" type="button" onClick={() => void imagesQuery.refetch()}>Prøv igen</button>
        </div>
      )}

      {imagesQuery.data?.length === 0 && (
        <p className="job-images-state">Der er ikke tilføjet billeder endnu.</p>
      )}

      {hasCollapsedImages && expanded && (
        <button
          id={toggleId}
          type="button"
          className="job-images-expand job-images-expand--collapse"
          aria-expanded="true"
          aria-controls={gridId}
          onClick={() => setExpanded(false)}
        >
          <ChevronUp size={17} aria-hidden="true" />
          Vis færre billeder
        </button>
      )}

      {images.length > 0 && (
        <div className="job-images-grid" id={gridId}>
          {visibleImages.map((image, index) => (
            <JobImageTile
              key={image.id}
              jobId={jobId}
              image={image}
              index={index}
              allowDelete={allowManage}
              deleting={deleteMutation.isPending && deleteMutation.variables === image.id}
              onPreview={() => setPreviewIndex(index)}
              onDelete={() => setImageToDelete(image.id)}
            />
          ))}
        </div>
      )}

      {hasCollapsedImages && !expanded && (
        <button
          id={toggleId}
          type="button"
          className="job-images-expand"
          aria-expanded="false"
          aria-controls={gridId}
          onClick={() => setExpanded(true)}
        >
          <ChevronDown size={17} aria-hidden="true" />
          Se flere billeder ({hiddenImageCount})
        </button>
      )}

      {previewIndex !== null && images.length > 0 && (
        <JobImagePreview
          jobId={jobId}
          images={images}
          index={previewIndex}
          onClose={() => setPreviewIndex(null)}
          onPrevious={() => setPreviewIndex((current) => current === null ? null : (current - 1 + images.length) % images.length)}
          onNext={() => setPreviewIndex((current) => current === null ? null : (current + 1) % images.length)}
        />
      )}

      <ConfirmDeleteDialog
        open={Boolean(imageToDelete)}
        title="Slet billede"
        message="Er du sikker på, at billedet skal slettes fra sagen?"
        onConfirm={() => void confirmDelete()}
        onClose={() => setImageToDelete(null)}
      />
    </section>
  );
}

type JobImageTileProps = {
  jobId: string;
  image: ImageInfo;
  index: number;
  allowDelete: boolean;
  deleting: boolean;
  onPreview: () => void;
  onDelete: () => void;
};

function JobImageTile({ jobId, image, index, allowDelete, deleting, onPreview, onDelete }: JobImageTileProps) {
  const tileRef = useRef<HTMLDivElement>(null);
  const [visible, setVisible] = useState(() => typeof IntersectionObserver === 'undefined');

  useEffect(() => {
    const element = tileRef.current;
    if (!element || visible || !('IntersectionObserver' in window)) return;

    const observer = new IntersectionObserver(
      (entries) => {
        if (entries.some((entry) => entry.isIntersecting)) {
          setVisible(true);
          observer.disconnect();
        }
      },
      { rootMargin: '200px' },
    );

    observer.observe(element);
    return () => observer.disconnect();
  }, [visible]);

  const imageQuery = useQuery({
    queryKey: jobImageThumbnailQueryKey(jobId, image.id),
    queryFn: ({ signal }) => fetchJobImageThumbnail(jobId, image.id, signal),
    enabled: visible,
    retry: false,
    staleTime: 5 * 60 * 1000,
  });
  const objectUrl = useObjectUrl(imageQuery.data);

  return (
    <div id={`job-image-tile-${image.id}`} ref={tileRef} className="job-image-tile">
      <button
        id={`job-image-preview-${image.id}`}
        type="button"
        className="job-image-preview-trigger"
        aria-label={`Åbn sagsbillede ${index + 1} i stor visning`}
        onClick={onPreview}
        disabled={!objectUrl}
      >
        {objectUrl ? (
          <img src={objectUrl} alt={`Sagsbillede ${index + 1}`} loading="lazy" />
        ) : imageQuery.isError ? (
          <div className="job-image-placeholder job-image-placeholder--error">Kunne ikke hente</div>
        ) : (
          <div className="job-image-placeholder" aria-label={`Henter sagsbillede ${index + 1}`}>
            <Loader2 size={18} className="spin" aria-hidden="true" />
          </div>
        )}
      </button>
      {allowDelete && (
        <button
          id={`job-image-delete-${image.id}`}
          type="button"
          className="job-image-delete"
          aria-label={`Slet sagsbillede ${index + 1}`}
          onClick={onDelete}
          disabled={deleting}
        >
          {deleting ? <Loader2 size={15} className="spin" aria-hidden="true" /> : <Trash2 size={15} aria-hidden="true" />}
        </button>
      )}
    </div>
  );
}

type JobImagePreviewProps = {
  jobId: string;
  images: ImageInfo[];
  index: number;
  onClose: () => void;
  onPrevious: () => void;
  onNext: () => void;
};

function JobImagePreview({ jobId, images, index, onClose, onPrevious, onNext }: JobImagePreviewProps) {
  const image = images[index];
  const imageQuery = useQuery({
    queryKey: image ? jobImageBlobQueryKey(jobId, image.id) : ['job-image-preview-missing'],
    queryFn: ({ signal }) => fetchJobImageBlob(jobId, image.id, signal),
    enabled: Boolean(image),
    retry: false,
    staleTime: 5 * 60 * 1000,
  });
  const objectUrl = useObjectUrl(imageQuery.data);
  const closeButtonRef = useRef<HTMLButtonElement>(null);
  const dialogRef = useModalAccessibility<HTMLDivElement>({
    open: Boolean(image),
    onClose,
    initialFocusRef: closeButtonRef,
  });

  useEffect(() => {
    const previousOverflow = document.body.style.overflow;
    document.body.style.overflow = 'hidden';

    const handleKeyDown = (event: KeyboardEvent) => {
      if (event.key === 'ArrowLeft' && images.length > 1) onPrevious();
      if (event.key === 'ArrowRight' && images.length > 1) onNext();
    };

    window.addEventListener('keydown', handleKeyDown);
    return () => {
      document.body.style.overflow = previousOverflow;
      window.removeEventListener('keydown', handleKeyDown);
    };
  }, [images.length, onNext, onPrevious]);

  if (!image) return null;

  return (
    <div
      className="job-image-preview-backdrop"
      onMouseDown={(event) => {
        if (event.target === event.currentTarget) onClose();
      }}
    >
      <div
        id={`job-image-preview-dialog-${image.id}`}
        ref={dialogRef}
        className="job-image-preview-dialog"
        role="dialog"
        aria-modal="true"
        aria-label={`Sagsbillede ${index + 1} af ${images.length}`}
        tabIndex={-1}
      >
        <div className="job-image-preview-toolbar">
          <span>{index + 1} / {images.length}</span>
          <button
            id={`job-image-preview-close-${image.id}`}
            ref={closeButtonRef}
            type="button"
            className="job-image-preview-control"
            aria-label="Luk billedvisning"
            onClick={onClose}
          >
            <X size={22} aria-hidden="true" />
          </button>
        </div>

        <div className="job-image-preview-content">
          {objectUrl ? (
            <img src={objectUrl} alt={`Sagsbillede ${index + 1} af ${images.length}`} />
          ) : imageQuery.isError ? (
            <div className="job-image-preview-state">Kunne ikke hente billedet.</div>
          ) : (
            <div className="job-image-preview-state">
              <Loader2 size={28} className="spin" aria-hidden="true" />
              Henter billede...
            </div>
          )}
        </div>

        {images.length > 1 && (
          <>
            <button
              id={`job-image-preview-previous-${image.id}`}
              type="button"
              className="job-image-preview-control job-image-preview-previous"
              aria-label="Forrige billede"
              onClick={onPrevious}
            >
              <ChevronLeft size={28} aria-hidden="true" />
            </button>
            <button
              id={`job-image-preview-next-${image.id}`}
              type="button"
              className="job-image-preview-control job-image-preview-next"
              aria-label="Næste billede"
              onClick={onNext}
            >
              <ChevronRight size={28} aria-hidden="true" />
            </button>
          </>
        )}
      </div>
    </div>
  );
}