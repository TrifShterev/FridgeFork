import { useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { Link } from "react-router";
import { isApiError } from "../../api/problem";
import { paths } from "../../app/paths";
import { useLanguage } from "../../i18n/useLanguage";
import { Button } from "../../ui/Button/Button";
import { PencilIcon, TrashIcon } from "../../ui/Icon/icons";
import { IconButton } from "../../ui/IconButton/IconButton";
import { Modal } from "../../ui/Modal/Modal";
import { Select } from "../../ui/Select/Select";
import { useToast } from "../../ui/Toast/toastContext";
import { useCapabilities } from "../auth/session";
import { FridgeNameDialog } from "./FridgeNameDialog";
import styles from "./FridgeSwitcher.module.css";
import { useFridges } from "./useFridges";

/**
 * Picks the active fridge (everything on the page follows it) and renames or deletes an extra one. Shown to a
 * signed-in user who can have extra fridges or already has more than one (a downgrade keeps the main fridge only).
 */
export function FridgeSwitcher() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const toast = useToast();
  const { canSaveFridges } = useCapabilities();
  const fridges = useFridges();
  const [renaming, setRenaming] = useState(false);
  const [deleting, setDeleting] = useState(false);
  const [busy, setBusy] = useState(false);
  const [picked, setPicked] = useState<string | null>(null);
  const cancelRef = useRef<HTMLButtonElement>(null);
  const selectRef = useRef<HTMLSelectElement>(null);
  const data = fridges.data;
  // A downgraded account keeps one visible fridge but may still have hidden ones: the note must stay reachable.
  if (
    !data ||
    (!canSaveFridges && data.fridges.length <= 1 && data.hiddenCount === 0)
  )
    return null;

  const nameOf = (name: string | null) => name ?? t("fridge.mainName");
  const active =
    data.fridges.find((fridge) => fridge.id === data.activeFridgeId) ??
    data.fridges[0];
  if (!active) return null;
  const disabled = fridges.switching || busy;
  // The Select only chooses; the Switch button commits, so arrowing through a closed select never switches.
  const chosen =
    picked !== null && data.fridges.some((fridge) => fridge.id === picked)
      ? picked
      : active.id;
  const failed = () => {
    toast.show({
      message: t("errors.generic"),
      tone: "error",
      "data-cy": "fridge-error",
    });
  };

  const switchTo = (id: string) => {
    if (id === active.id || disabled) return;
    setBusy(true);
    fridges
      .activate(id)
      .then(() => {
        const next = data.fridges.find((fridge) => fridge.id === id);
        toast.show({
          message: t("fridge.switchedTo", { name: nameOf(next?.name ?? null) }),
          tone: "success",
          "data-cy": "fridge-switched-toast",
        });
      }, failed)
      .finally(() => {
        setBusy(false);
        setPicked(null);
        selectRef.current?.focus();
      });
  };

  const confirmDelete = () => {
    setDeleting(false);
    setBusy(true);
    fridges
      .remove(active.id)
      .then(
        () => {
          toast.show({
            message: t("fridge.deleted", { name: nameOf(active.name) }),
            tone: "success",
            "data-cy": "fridge-deleted-toast",
          });
        },
        (error: unknown) => {
          if (isApiError(error) && error.status === 404) return;
          failed();
        },
      )
      .finally(() => {
        setBusy(false);
      });
  };

  return (
    <div className={styles.switcher} data-cy="fridge-switcher-wrap">
      <div className={styles.row}>
        <Select
          className={styles.select}
          label={t("fridge.switcher.label")}
          ref={selectRef}
          value={chosen}
          aria-disabled={disabled || undefined}
          aria-busy={disabled || undefined}
          options={data.fridges.map((fridge) => ({
            value: fridge.id,
            label: t("fridge.switcher.option", {
              name: nameOf(fridge.name),
              count: fridge.itemCount,
            }),
          }))}
          onChange={(event) => {
            if (!disabled) setPicked(event.target.value);
          }}
          data-cy="fridge-switcher"
        />
        {chosen !== active.id ? (
          <Button
            variant="primary"
            size="sm"
            aria-disabled={disabled || undefined}
            onClick={() => {
              switchTo(chosen);
            }}
            data-cy="fridge-switch-go"
          >
            {t("fridge.switcher.go")}
          </Button>
        ) : null}
        {active.isMain ? null : (
          <>
            <IconButton
              icon={<PencilIcon />}
              aria-label={t("fridge.switcher.rename", {
                name: nameOf(active.name),
              })}
              disabled={disabled}
              onClick={() => {
                setRenaming(true);
              }}
              data-cy="fridge-rename"
            />
            <IconButton
              icon={<TrashIcon />}
              aria-label={t("fridge.switcher.delete", {
                name: nameOf(active.name),
              })}
              disabled={disabled}
              onClick={() => {
                setDeleting(true);
              }}
              data-cy="fridge-delete"
            />
          </>
        )}
      </div>
      {data.hiddenCount > 0 ? (
        <p className={styles.note} data-cy="fridge-hidden-note">
          {t("fridge.hiddenNote", { count: data.hiddenCount })}{" "}
          <Link to={paths.pro(lang)} className={styles.noteLink}>
            {t("fridge.hiddenNoteLink")}
          </Link>
        </p>
      ) : null}

      {active.name !== null ? (
        <FridgeNameDialog
          mode="rename"
          open={renaming}
          fridgeId={active.id}
          currentName={active.name}
          onClose={() => {
            setRenaming(false);
          }}
        />
      ) : null}

      <Modal
        open={deleting}
        onClose={() => {
          setDeleting(false);
        }}
        title={t("fridge.deleteConfirm.title", { name: nameOf(active.name) })}
        description={t("fridge.deleteConfirm.body", {
          count: active.itemCount,
        })}
        initialFocusRef={cancelRef}
        data-cy="fridge-delete-dialog"
      >
        <div className={styles.confirmActions}>
          <Button
            ref={cancelRef}
            variant="outline"
            onClick={() => {
              setDeleting(false);
            }}
            data-cy="fridge-delete-cancel"
          >
            {t("common.cancel")}
          </Button>
          <Button
            variant="danger"
            onClick={confirmDelete}
            data-cy="fridge-delete-confirm"
          >
            {t("fridge.deleteConfirm.confirm")}
          </Button>
        </div>
      </Modal>
    </div>
  );
}
